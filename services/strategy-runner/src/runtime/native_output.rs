//! Trusted local Docker attach, no TTY, stdin, logs, shell or researcher endpoints.
//! Docker's non-TTY attach response is an eight-byte-header multiplexed stream.
//! Keep all transport/daemon failures separate from user stdout and stderr.
use super::docker_container::ContainerCreationReceipt;
use super::docker_engine::verify_engine;
use super::docker_transport::DockerTransport;
use super::execution_output::{
    CaptureIssue, MAX_OUTPUT_CHUNK_BYTES, OutputChannel, OutputEvidence,
};
use super::sandbox_lifecycle::{SandboxIdentity, StopReason};
use rustix::net::{AddressFamily, SocketAddrUnix, SocketFlags, SocketType, connect, socket_with};
use std::io::{Read, Write};
use std::os::unix::net::UnixStream;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex, MutexGuard};
use std::time::{Duration, Instant};
use tokio::task::JoinHandle;

const SOCKET: &str = "/var/run/docker.sock";
const HEADER_LIMIT: usize = 8192;
const ATTACH_BUDGET: Duration = Duration::from_secs(5);
const POLL: Duration = Duration::from_millis(2);
const DRAIN_BUDGET: Duration = Duration::from_secs(2);

fn lock(shared: &Mutex<OutputEvidence>) -> MutexGuard<'_, OutputEvidence> {
    shared.lock().unwrap_or_else(|poisoned| {
        let mut evidence = poisoned.into_inner();
        evidence.fail(CaptureIssue::Transport);
        evidence
    })
}

fn require_identity(
    expected: &SandboxIdentity,
    actual: &SandboxIdentity,
) -> Result<(), CaptureIssue> {
    if expected != actual {
        return Err(CaptureIssue::AttachFailed);
    }
    Ok(())
}

fn attach_request(api: &str, id: &str) -> Result<String, CaptureIssue> {
    if id.len() != 64
        || !id
            .bytes()
            .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
        || api.len() > 16
        || !api.split_once('.').is_some_and(|(a, b)| {
            !a.is_empty()
                && !b.is_empty()
                && a.bytes().all(|c| c.is_ascii_digit())
                && b.bytes().all(|c| c.is_ascii_digit())
        })
    {
        return Err(CaptureIssue::Protocol);
    }
    Ok(format!(
        "POST /v{api}/containers/{id}/attach?stream=1&stdout=1&stderr=1&stdin=0&logs=0 HTTP/1.1\r\nHost: localhost\r\nConnection: Upgrade\r\nUpgrade: tcp\r\nContent-Length: 0\r\n\r\n"
    ))
}

fn validate_headers(bytes: &[u8]) -> Result<(), CaptureIssue> {
    let text = std::str::from_utf8(bytes).map_err(|_| CaptureIssue::Protocol)?;
    let mut lines = text.split("\r\n");
    let status = lines.next().ok_or(CaptureIssue::Protocol)?;
    let mut status_parts = status.splitn(3, ' ');
    if status_parts.next() != Some("HTTP/1.1")
        || !matches!(status_parts.next(), Some("101" | "200"))
    {
        return Err(CaptureIssue::Protocol);
    }
    let mut content_type = None;
    for line in lines {
        if line.is_empty() {
            continue;
        }
        let (key, value) = line.split_once(':').ok_or(CaptureIssue::Protocol)?;
        let value = value.trim();
        if key.eq_ignore_ascii_case("content-type") {
            if content_type.replace(value).is_some() {
                return Err(CaptureIssue::Protocol);
            }
        } else if key.eq_ignore_ascii_case("transfer-encoding")
            || (key.eq_ignore_ascii_case("content-length") && value != "0")
        {
            return Err(CaptureIssue::Protocol);
        }
    }
    // Older compatible daemon APIs use raw-stream even for non-TTY attach.
    if !matches!(
        content_type,
        Some("application/vnd.docker.raw-stream" | "application/vnd.docker.multiplexed-stream")
    ) {
        return Err(CaptureIssue::Protocol);
    }
    Ok(())
}

async fn pause(deadline: Instant) -> Result<(), CaptureIssue> {
    let remaining = deadline.saturating_duration_since(Instant::now());
    if remaining.is_zero() {
        return Err(CaptureIssue::AttachFailed);
    }
    tokio::time::sleep(POLL.min(remaining)).await;
    Ok(())
}

async fn handshake(
    stream: &mut UnixStream,
    request: &[u8],
    deadline: Instant,
) -> Result<Vec<u8>, CaptureIssue> {
    let mut sent = 0;
    while sent < request.len() {
        if Instant::now() >= deadline {
            return Err(CaptureIssue::AttachFailed);
        }
        match stream.write(&request[sent..]) {
            Ok(0) => return Err(CaptureIssue::Transport),
            Ok(count) => sent += count,
            Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => pause(deadline).await?,
            Err(error) if error.kind() == std::io::ErrorKind::Interrupted => continue,
            Err(_) => return Err(CaptureIssue::Transport),
        }
    }
    let mut headers = Vec::new();
    let mut buf = [0u8; 4096];
    loop {
        if Instant::now() >= deadline {
            return Err(CaptureIssue::AttachFailed);
        }
        match stream.read(&mut buf) {
            Ok(0) => return Err(CaptureIssue::Transport),
            Ok(count) => {
                headers.extend_from_slice(&buf[..count]);
                if let Some(index) = headers.windows(4).position(|bytes| bytes == b"\r\n\r\n") {
                    if index + 4 > HEADER_LIMIT {
                        return Err(CaptureIssue::Protocol);
                    }
                    validate_headers(&headers[..index])?;
                    return Ok(headers.split_off(index + 4));
                }
                if headers.len() >= HEADER_LIMIT {
                    return Err(CaptureIssue::Protocol);
                }
            }
            Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => pause(deadline).await?,
            Err(error) if error.kind() == std::io::ErrorKind::Interrupted => continue,
            Err(_) => return Err(CaptureIssue::Transport),
        }
    }
}

#[derive(Default)]
struct Decoder {
    header: [u8; 8],
    header_used: usize,
    remaining: u32,
    channel: Option<OutputChannel>,
}
impl Decoder {
    fn feed(&mut self, mut input: &[u8], output: &mut OutputEvidence) -> Result<(), CaptureIssue> {
        while !input.is_empty() {
            if self.remaining == 0 {
                let count = (8 - self.header_used).min(input.len());
                self.header[self.header_used..self.header_used + count]
                    .copy_from_slice(&input[..count]);
                self.header_used += count;
                input = &input[count..];
                if self.header_used < 8 {
                    continue;
                }
                if self.header[1..4] != [0, 0, 0] {
                    return Err(CaptureIssue::Protocol);
                }
                self.channel = Some(match self.header[0] {
                    1 => OutputChannel::Stdout,
                    2 => OutputChannel::Stderr,
                    // 0 is stdin; 3 is daemon/system error. Neither is user output.
                    _ => return Err(CaptureIssue::Protocol),
                });
                self.remaining = u32::from_be_bytes([
                    self.header[4],
                    self.header[5],
                    self.header[6],
                    self.header[7],
                ]);
                self.header_used = 0;
                if self.remaining == 0 {
                    continue;
                }
            }
            let count = (self.remaining as usize).min(input.len());
            output.ingest(self.channel.ok_or(CaptureIssue::Protocol)?, &input[..count]);
            self.remaining -= count as u32;
            input = &input[count..];
        }
        Ok(())
    }
    fn complete(&self) -> bool {
        self.header_used == 0 && self.remaining == 0
    }
}

/// One connection and one reader task for one exact verified container.
/// Never detach a reader task on owner drop. No unbounded reads or log files.
#[derive(Debug)]
pub(super) struct CaptureSession {
    shared: Arc<Mutex<OutputEvidence>>,
    released: Arc<AtomicBool>,
    task: Option<JoinHandle<()>>,
}
impl CaptureSession {
    pub(super) async fn start(
        transport: &DockerTransport,
        creation: &ContainerCreationReceipt,
        expected: &SandboxIdentity,
        limit: usize,
        deadline: Instant,
    ) -> Result<Self, CaptureIssue> {
        require_identity(expected, creation.identity())?;
        if transport.endpoint() != "unix:///var/run/docker.sock"
            || limit == 0
            || limit > super::execution_output::MAX_OUTPUT_BYTES
        {
            return Err(CaptureIssue::AttachFailed);
        }
        #[cfg(test)]
        if transport.output_fault.load(Ordering::Acquire) == 1 {
            return Err(CaptureIssue::AttachFailed);
        }
        let deadline = deadline.min(Instant::now() + ATTACH_BUDGET);
        let engine_id = creation
            .plan()
            .labels()
            .get("io.quantdesk.engine")
            .ok_or(CaptureIssue::AttachFailed)?;
        let engine = verify_engine(transport, engine_id, deadline)
            .await
            .map_err(|_| CaptureIssue::AttachFailed)?;
        if engine.cgroup_driver() != creation.plan().cgroup_plan().driver().as_str() {
            return Err(CaptureIssue::AttachFailed);
        }
        let request = attach_request(
            engine.negotiated_api_version(),
            creation.identity().runtime_id(),
        )?;
        let fd = socket_with(
            AddressFamily::UNIX,
            SocketType::STREAM,
            SocketFlags::NONBLOCK | SocketFlags::CLOEXEC,
            None,
        )
        .map_err(|_| CaptureIssue::AttachFailed)?;
        let address = SocketAddrUnix::new(SOCKET).map_err(|_| CaptureIssue::AttachFailed)?;
        // On Linux AF_UNIX a full accept queue returns EAGAIN, not a blocking connect.
        // Fail closed instead of retrying an uncertain attachment.
        connect(&fd, &address).map_err(|_| CaptureIssue::AttachFailed)?;
        let mut stream = UnixStream::from(fd);
        let initial = handshake(&mut stream, request.as_bytes(), deadline).await?;
        if !initial.is_empty() {
            return Err(CaptureIssue::BeforeRelease);
        }
        #[cfg(test)]
        let fail_after_data = transport.output_fault.load(Ordering::Acquire) == 2;
        #[cfg(not(test))]
        let fail_after_data = false;
        Ok(Self::spawn(stream, limit, fail_after_data))
    }
    fn spawn(mut stream: UnixStream, limit: usize, fail_after_data: bool) -> Self {
        let shared = Arc::new(Mutex::new(OutputEvidence::new(limit)));
        let released = Arc::new(AtomicBool::new(false));
        let data = Arc::clone(&shared);
        let authorized = Arc::clone(&released);
        let task = tokio::spawn(async move {
            let mut decoder = Decoder::default();
            let mut buf = [0u8; MAX_OUTPUT_CHUNK_BYTES];
            loop {
                match stream.read(&mut buf) {
                    Ok(0) => {
                        let mut evidence = lock(&data);
                        if !authorized.load(Ordering::Acquire) {
                            evidence.fail(CaptureIssue::BeforeRelease);
                        } else if decoder.complete() {
                            evidence.finish_stream();
                        } else {
                            evidence.fail(CaptureIssue::Protocol);
                        }
                        break;
                    }
                    Ok(count) => {
                        {
                            let mut evidence = lock(&data);
                            if !authorized.load(Ordering::Acquire) {
                                evidence.fail(CaptureIssue::BeforeRelease);
                                break;
                            }
                            if let Err(issue) = decoder.feed(&buf[..count], &mut evidence) {
                                evidence.fail(issue);
                                break;
                            }
                            if fail_after_data && evidence.observed_bytes() > 0 {
                                evidence.fail(CaptureIssue::Transport);
                                break;
                            }
                        }
                        // Even an endless flood yields to watchdog and control operations.
                        tokio::task::yield_now().await;
                    }
                    Err(error) if error.kind() == std::io::ErrorKind::WouldBlock => {
                        tokio::time::sleep(POLL).await
                    }
                    Err(error) if error.kind() == std::io::ErrorKind::Interrupted => {
                        tokio::task::yield_now().await
                    }
                    Err(_) => {
                        lock(&data).fail(CaptureIssue::Transport);
                        break;
                    }
                }
            }
        });
        Self {
            shared,
            released,
            task: Some(task),
        }
    }
    pub(super) fn authorize_release(&self) {
        self.released.store(true, Ordering::Release);
    }
    pub(super) fn record_output_stop(&self) {
        lock(&self.shared).record_output_stop();
    }
    pub(super) fn stop_reason(&self) -> Option<StopReason> {
        let mut evidence = lock(&self.shared);
        if !evidence.stream_ended()
            && evidence.issue().is_none()
            && self.task.as_ref().is_some_and(JoinHandle::is_finished)
        {
            evidence.fail(CaptureIssue::Transport);
        }
        if evidence.limit_exceeded() {
            Some(StopReason::ResourceLimit)
        } else if evidence.issue().is_some() {
            Some(StopReason::InfrastructureFailure)
        } else {
            None
        }
    }
    pub(super) async fn finish(mut self, deadline: Instant, verified: bool) -> OutputEvidence {
        if let Some(task) = self.task.as_mut() {
            let deadline = deadline.min(Instant::now() + DRAIN_BUDGET);
            match tokio::time::timeout_at(tokio::time::Instant::from_std(deadline), &mut *task)
                .await
            {
                Ok(Ok(())) => {}
                Ok(Err(_)) => lock(&self.shared).fail(CaptureIssue::Transport),
                Err(_) => {
                    task.abort();
                    let _ = task.await;
                    lock(&self.shared).fail(CaptureIssue::DrainDeadline);
                }
            }
        }
        let _ = self.task.take();
        let mut evidence = lock(&self.shared);
        if !verified {
            evidence.fail(CaptureIssue::UnverifiedExecution);
        }
        std::mem::replace(&mut *evidence, OutputEvidence::not_applicable())
    }
}
impl Drop for CaptureSession {
    fn drop(&mut self) {
        if let Some(task) = self.task.take() {
            task.abort();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::super::execution_output::CaptureStatus;
    use super::*;
    fn frame(channel: u8, data: &[u8]) -> Vec<u8> {
        let mut result = vec![channel, 0, 0, 0];
        result.extend_from_slice(&(data.len() as u32).to_be_bytes());
        result.extend_from_slice(data);
        result
    }
    #[test]
    fn validates_fixed_request_and_upgrade() {
        let id = "a".repeat(64);
        let request = attach_request("1.52", &id).unwrap();
        assert!(request.starts_with(&format!("POST /v1.52/containers/{id}/attach?")));
        assert!(request.contains("stdin=0&logs=0"));
        use crate::runtime::sandbox_lifecycle::AttemptIdentity;
        let original = SandboxIdentity::new(
            AttemptIdentity::new("exec", "attempt", "worker", 1).unwrap(),
            &id,
        )
        .unwrap();
        let stale = SandboxIdentity::new(
            AttemptIdentity::new("exec", "attempt", "worker", 2).unwrap(),
            &id,
        )
        .unwrap();
        assert!(require_identity(&original, &original).is_ok());
        assert!(require_identity(&original, &stale).is_err());
        assert!(attach_request("1.52", "../other").is_err());
        assert!(attach_request("1.52\r\n", &id).is_err());
        assert!(
            validate_headers(
                b"HTTP/1.1 101 UPGRADED\r\nContent-Type: application/vnd.docker.multiplexed-stream"
            )
            .is_ok()
        );
        assert!(
            validate_headers(
                b"HTTP/1.1 500 Error\r\nContent-Type: application/vnd.docker.raw-stream"
            )
            .is_err()
        );
        assert!(validate_headers(b"HTTP/1.1 101 UPGRADED\r\nContent-Type: application/vnd.docker.raw-stream\r\nTransfer-Encoding: chunked").is_err());
    }
    #[test]
    fn frames_survive_every_byte_boundary_and_share_budget() {
        let mut bytes = frame(1, b"hello");
        bytes.extend(frame(2, b"world"));
        for split in 0..=bytes.len() {
            let mut decoder = Decoder::default();
            let mut output = OutputEvidence::new(9);
            decoder.feed(&bytes[..split], &mut output).unwrap();
            decoder.feed(&bytes[split..], &mut output).unwrap();
            assert!(decoder.complete());
            assert_eq!(output.stdout().bytes(), b"hello");
            assert_eq!(output.stderr().bytes(), b"worl");
            assert!(output.limit_exceeded());
        }
    }
    #[test]
    fn rejects_daemon_frames_and_partial_payload() {
        let mut decoder = Decoder::default();
        let mut output = OutputEvidence::new(10);
        assert!(
            decoder
                .feed(&frame(3, b"daemon error"), &mut output)
                .is_err()
        );
        assert_eq!(output.captured_bytes(), 0);
        let mut decoder = Decoder::default();
        decoder
            .feed(&[1, 0, 0, 0, 255, 255, 255, 255, 42], &mut output)
            .unwrap();
        assert!(!decoder.complete());
        assert_eq!(output.stdout().bytes(), &[42]);
    }
    #[tokio::test]
    async fn receives_exact_output_and_reports_truncated_frame() {
        for partial in [false, true] {
            let (reader, mut writer) = UnixStream::pair().unwrap();
            reader.set_nonblocking(true).unwrap();
            let capture = CaptureSession::spawn(reader, 100, false);
            capture.authorize_release();
            let bytes = frame(1, b"hello");
            writer
                .write_all(if partial {
                    &bytes[..bytes.len() - 1]
                } else {
                    &bytes
                })
                .unwrap();
            drop(writer);
            let output = capture
                .finish(Instant::now() + Duration::from_secs(1), true)
                .await;
            assert_eq!(
                output.status(),
                if partial {
                    CaptureStatus::Partial
                } else {
                    CaptureStatus::Complete
                }
            );
        }
    }
    #[tokio::test]
    async fn drain_timeout_preserves_partial_evidence() {
        let (reader, mut writer) = UnixStream::pair().unwrap();
        reader.set_nonblocking(true).unwrap();
        let capture = CaptureSession::spawn(reader, 100, false);
        capture.authorize_release();
        writer.write_all(&frame(2, b"error")).unwrap();
        let deadline = Instant::now() + Duration::from_secs(1);
        while lock(&capture.shared).captured_bytes() == 0 {
            assert!(Instant::now() < deadline);
            tokio::time::sleep(POLL).await;
        }
        let output = capture
            .finish(Instant::now() + Duration::from_millis(30), true)
            .await;
        assert_eq!(output.stderr().bytes(), b"error");
        assert_eq!(output.issue(), Some(CaptureIssue::DrainDeadline));
    }
}

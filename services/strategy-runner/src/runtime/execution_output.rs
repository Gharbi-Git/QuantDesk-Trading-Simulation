//! Local, bounded process output. Bytes are untrusted data, never control messages.
//! The QEC wire projection, durable sequencing and publication belong to later phases.
use std::fmt;

pub const MAX_OUTPUT_CHUNK_BYTES: usize = 16 * 1024;
pub const MAX_OUTPUT_BYTES: usize =
    super::sandbox_specification::STANDARD_SCRIPT_LIMITS.max_output_bytes as usize;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum OutputChannel {
    Stdout,
    Stderr,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CaptureIssue {
    AttachFailed,
    Transport,
    Protocol,
    DrainDeadline,
    UnverifiedExecution,
    BeforeRelease,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CaptureStatus {
    Complete,
    Partial,
    Unavailable,
    NotApplicable,
}

#[derive(Default, Clone, PartialEq, Eq)]
pub struct StreamOutput {
    bytes: Vec<u8>,
    observed: u64,
}

impl fmt::Debug for StreamOutput {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        f.debug_struct("StreamOutput")
            .field("captured_bytes", &self.bytes.len())
            .field("observed_bytes", &self.observed)
            .finish()
    }
}
impl StreamOutput {
    pub fn bytes(&self) -> &[u8] {
        &self.bytes
    }
    pub fn observed_bytes(&self) -> u64 {
        self.observed
    }
    pub fn discarded_bytes(&self) -> u64 {
        self.observed.saturating_sub(self.bytes.len() as u64)
    }
    pub fn valid_utf8(&self) -> bool {
        std::str::from_utf8(&self.bytes).is_ok()
    }
    /// Decode only after collection so split UTF-8 sequences survive read boundaries.
    /// Replacement expansion is bounded by three times the retained raw bytes.
    pub fn text(&self) -> std::borrow::Cow<'_, str> {
        String::from_utf8_lossy(&self.bytes)
    }
    /// Bounded decoded chunks, also conservatively bounding each JSON string.
    /// Full QEC envelope limits and report delivery belong to later phases.
    pub fn text_chunks(&self) -> Vec<String> {
        let text = self.text();
        let mut chunks = Vec::new();
        let mut start = 0;
        let mut encoded = 2; // JSON string delimiters; bound escaped text as well.
        for (offset, character) in text.char_indices() {
            let cost = match character {
                '\u{0000}'..='\u{001f}' => 6,
                '"' | '\\' => 2,
                _ => character.len_utf8(),
            };
            if encoded + cost > MAX_OUTPUT_CHUNK_BYTES {
                chunks.push(text[start..offset].to_owned());
                start = offset;
                encoded = 2;
            }
            encoded += cost;
        }
        if start < text.len() {
            chunks.push(text[start..].to_owned());
        }
        chunks
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct OutputEvidence {
    stdout: StreamOutput,
    stderr: StreamOutput,
    limit: usize,
    eof: bool,
    issue: Option<CaptureIssue>,
    applicable: bool,
    output_stop_accepted: bool,
}
impl OutputEvidence {
    pub(super) fn new(limit: usize) -> Self {
        Self {
            stdout: StreamOutput::default(),
            stderr: StreamOutput::default(),
            limit: limit.min(MAX_OUTPUT_BYTES),
            eof: false,
            issue: None,
            applicable: true,
            output_stop_accepted: false,
        }
    }
    #[cfg(target_os = "linux")]
    pub(super) fn unavailable(issue: CaptureIssue) -> Self {
        let mut evidence = Self::new(MAX_OUTPUT_BYTES);
        evidence.fail(issue);
        evidence
    }
    pub fn not_applicable() -> Self {
        let mut evidence = Self::new(MAX_OUTPUT_BYTES);
        evidence.applicable = false;
        evidence
    }
    pub fn stdout(&self) -> &StreamOutput {
        &self.stdout
    }
    pub fn stderr(&self) -> &StreamOutput {
        &self.stderr
    }
    pub fn captured_bytes(&self) -> usize {
        self.stdout.bytes.len() + self.stderr.bytes.len()
    }
    pub fn observed_bytes(&self) -> u64 {
        self.stdout.observed.saturating_add(self.stderr.observed)
    }
    pub fn limit_exceeded(&self) -> bool {
        self.observed_bytes() > self.limit as u64
    }
    pub fn output_stop_accepted(&self) -> bool {
        self.output_stop_accepted
    }
    #[cfg(target_os = "linux")]
    pub(super) fn record_output_stop(&mut self) {
        self.output_stop_accepted = true;
    }
    pub fn issue(&self) -> Option<CaptureIssue> {
        self.issue
    }
    pub fn stream_ended(&self) -> bool {
        self.eof
    }
    pub fn status(&self) -> CaptureStatus {
        if !self.applicable {
            return CaptureStatus::NotApplicable;
        }
        if self.eof && self.issue.is_none() && !self.limit_exceeded() {
            return CaptureStatus::Complete;
        }
        if self.captured_bytes() == 0 && !self.limit_exceeded() {
            CaptureStatus::Unavailable
        } else {
            CaptureStatus::Partial
        }
    }
    #[cfg(any(target_os = "linux", test))]
    pub(super) fn fail(&mut self, issue: CaptureIssue) {
        self.issue.get_or_insert(issue);
    }
    #[cfg(any(target_os = "linux", test))]
    pub(super) fn finish_stream(&mut self) {
        self.eof = true;
    }
    #[cfg(any(target_os = "linux", test))]
    pub(super) fn ingest(&mut self, channel: OutputChannel, data: &[u8]) {
        let retain = data
            .len()
            .min(self.limit.saturating_sub(self.captured_bytes()));
        let stream = match channel {
            OutputChannel::Stdout => &mut self.stdout,
            OutputChannel::Stderr => &mut self.stderr,
        };
        stream.observed = stream.observed.saturating_add(data.len() as u64);
        stream.bytes.extend_from_slice(&data[..retain]);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn shared_budget_exact_and_one_byte_over() {
        let mut output = OutputEvidence::new(5);
        output.ingest(OutputChannel::Stdout, b"abc");
        output.ingest(OutputChannel::Stderr, b"de");
        output.finish_stream();
        assert_eq!(output.status(), CaptureStatus::Complete);
        output.ingest(OutputChannel::Stderr, b"f");
        assert_eq!(output.status(), CaptureStatus::Partial);
        assert_eq!(output.captured_bytes(), 5);
        assert_eq!(output.observed_bytes(), 6);
        assert_eq!(output.stderr().discarded_bytes(), 1);
        assert!(output.limit_exceeded());
    }
    #[test]
    fn split_unicode_and_invalid_bytes() {
        let mut output = OutputEvidence::new(20);
        output.ingest(OutputChannel::Stdout, &[0xe2, 0x82]);
        output.ingest(OutputChannel::Stdout, &[0xac, 0xff]);
        assert_eq!(output.stdout().text(), "€�");
        assert!(!output.stdout().valid_utf8());
        assert_eq!(output.stdout().bytes(), &[0xe2, 0x82, 0xac, 0xff]);
    }
    #[test]
    fn decoded_chunks_are_utf8_safe_and_bounded() {
        let mut output = OutputEvidence::new(MAX_OUTPUT_BYTES);
        let raw = "€".repeat(MAX_OUTPUT_CHUNK_BYTES);
        output.ingest(OutputChannel::Stdout, raw.as_bytes());
        let chunks = output.stdout().text_chunks();
        assert!(
            chunks
                .iter()
                .all(|chunk| chunk.len() <= MAX_OUTPUT_CHUNK_BYTES)
        );
        assert_eq!(chunks.concat(), raw);
        let mut escaped = OutputEvidence::new(MAX_OUTPUT_BYTES);
        escaped.ingest(OutputChannel::Stderr, &vec![0; MAX_OUTPUT_CHUNK_BYTES]);
        assert!(
            escaped
                .stderr()
                .text_chunks()
                .iter()
                .all(|chunk| serde_json::to_string(chunk).unwrap().len() <= MAX_OUTPUT_CHUNK_BYTES)
        );
    }
    #[test]
    fn empty_complete_is_not_missing() {
        let mut output = OutputEvidence::new(MAX_OUTPUT_BYTES);
        assert_eq!(output.status(), CaptureStatus::Unavailable);
        output.finish_stream();
        assert_eq!(output.status(), CaptureStatus::Complete);
        output.fail(CaptureIssue::UnverifiedExecution);
        assert_eq!(output.status(), CaptureStatus::Unavailable);
        assert_eq!(
            OutputEvidence::not_applicable().status(),
            CaptureStatus::NotApplicable
        );
    }
    #[test]
    fn debug_does_not_echo_researcher_text() {
        let mut output = OutputEvidence::new(100);
        output.ingest(OutputChannel::Stdout, b"RESEARCHER_SECRET");
        assert!(!format!("{output:?}").contains("RESEARCHER_SECRET"));
    }
}

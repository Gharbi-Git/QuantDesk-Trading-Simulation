//! M05 — Trusted reference startup gate.
//!
//! Provides immutable launcher arguments and bounded
//! verification of Linux process signal readiness.
//!
//! Readiness alone does not authorize execution.
//! The worker must independently verify the attempt,
//! container identity, launch identity and cgroup
//! membership before sending the release signal.

use std::error::Error;
use std::fmt;

pub const GATE_EXECUTABLE: &str = "/usr/local/bin/python3";

pub const GATE_ENTRY_POINT: &str = "/workspace/main.py";

pub const RELEASE_SIGNAL: &str = "SIGUSR1";

pub const GATE_TIMEOUT_SECONDS: u64 = 30;

pub const MAX_STATUS_BYTES: usize = 16 * 1024;

pub const MAX_COMMAND_LINE_BYTES: usize = 16 * 1024;

pub const GATE_EXIT_TIMEOUT: i32 = 124;

pub const GATE_EXIT_FAILURE: i32 = 125;

pub const GATE_EXIT_CANCELLED: i32 = 143;

const LAUNCHER_SOURCE: &str = include_str!("reference_gate.py");

// Linux amd64 and arm64 signal numbers.
//
// Signal masks use bit position signal_number - 1.
const SIGUSR1_MASK: u64 = 1 << 9;

const SIGUSR2_MASK: u64 = 1 << 11;

const SIGTERM_MASK: u64 = 1 << 14;

const REQUIRED_SIGNAL_MASK: u64 = SIGUSR1_MASK | SIGTERM_MASK;

// ---------------------------------------------------------------------
// Gate errors
// ---------------------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum GateError {
    InvalidStatusDocument,

    StatusDocumentTooLarge,

    MissingSignalField,

    DuplicateSignalField,

    InvalidSignalMask,

    InvalidCommandLine,
}

impl fmt::Display for GateError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Reference startup gate failed: {self:?}")
    }
}

impl Error for GateError {}

pub type GateResult<T> = Result<T, GateError>;

// ---------------------------------------------------------------------
// Immutable launcher configuration
// ---------------------------------------------------------------------

/// Returns the trusted launcher source.
///
/// Normalize Windows line endings so that the
/// executable argument representation is stable.
pub fn launcher_source() -> String {
    LAUNCHER_SOURCE
        .replace("\r\n", "\n")
        .trim_end_matches(['\r', '\n'])
        .to_owned()
}

/// Returns the exact arguments passed after the
/// approved Python executable.
///
/// No user arguments or source text are interpolated
/// into the trusted launcher.
pub fn gate_arguments() -> Vec<String> {
    vec![
        "-I".to_owned(),
        "-S".to_owned(),
        "-B".to_owned(),
        "-u".to_owned(),
        "-c".to_owned(),
        launcher_source(),
    ]
}

/// Returns the complete approved launcher argv.
pub fn gate_argv() -> Vec<String> {
    let mut arguments = vec![GATE_EXECUTABLE.to_owned()];

    arguments.extend(gate_arguments());

    arguments
}

// ---------------------------------------------------------------------
// Linux process command-line verification
// ---------------------------------------------------------------------

/// Verifies the exact NUL-delimited command line
/// exposed by Linux /proc/PID/cmdline.
///
/// This verifies a supplied document, not its origin.
pub fn verify_gate_command_line(bytes: &[u8]) -> GateResult<()> {
    if bytes.is_empty() || bytes.len() > MAX_COMMAND_LINE_BYTES {
        return Err(GateError::InvalidCommandLine);
    }

    let mut expected = Vec::new();

    for argument in gate_argv() {
        expected.extend_from_slice(argument.as_bytes());

        expected.push(0);
    }

    if bytes != expected.as_slice() {
        return Err(GateError::InvalidCommandLine);
    }

    Ok(())
}

// ---------------------------------------------------------------------
// Bounded signal readiness parsing
// ---------------------------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct SignalStatus {
    caught: u64,

    blocked: u64,

    ignored: u64,

    pending: u64,

    shared_pending: u64,
}

impl SignalStatus {
    fn ready(self, required: u64) -> bool {
        // Both cancellation and release handlers
        // must have been installed.
        let handlers_installed = self.caught & required == required;

        // Neither signal may be blocked or ignored.
        let signals_available = self.blocked & required == 0 && self.ignored & required == 0;

        // Unexpected pending authorization or
        // cancellation must not establish readiness.
        let no_pending_control_signals =
            self.pending & required == 0 && self.shared_pending & required == 0;

        handlers_installed && signals_available && no_pending_control_signals
    }
}

/// Classifies a bounded Linux process status document.
///
/// Ok(true): expected signal handlers are installed.
/// Ok(false): the process is not ready for release.
/// Err: the supplied evidence is invalid.
///
/// This does not establish complete runtime binding.
pub fn gate_signal_handlers_ready(bytes: &[u8]) -> GateResult<bool> {
    Ok(parse_signal_status(bytes)?.ready(REQUIRED_SIGNAL_MASK))
}

/// The replacement must catch SIGUSR2, which the original gate never
/// installs. This excludes stale first-stage readiness during exec.
pub fn bootstrap_signal_handlers_ready(bytes: &[u8]) -> GateResult<bool> {
    Ok(parse_signal_status(bytes)?.ready(SIGUSR2_MASK | SIGTERM_MASK))
}

fn parse_signal_status(bytes: &[u8]) -> GateResult<SignalStatus> {
    if bytes.is_empty() {
        return Err(GateError::InvalidStatusDocument);
    }

    if bytes.len() > MAX_STATUS_BYTES {
        return Err(GateError::StatusDocumentTooLarge);
    }

    let document = std::str::from_utf8(bytes).map_err(|_| GateError::InvalidStatusDocument)?;

    if !document.ends_with('\n') || document.contains('\0') || document.contains('\r') {
        return Err(GateError::InvalidStatusDocument);
    }

    let mut caught = None;

    let mut blocked = None;

    let mut ignored = None;

    let mut pending = None;

    let mut shared_pending = None;

    for line in document.lines() {
        let Some((field, value)) = line.split_once(':') else {
            continue;
        };

        let destination = match field {
            "SigCgt" => &mut caught,

            "SigBlk" => &mut blocked,

            "SigIgn" => &mut ignored,

            "SigPnd" => &mut pending,

            "ShdPnd" => &mut shared_pending,

            _ => continue,
        };

        if destination.is_some() {
            return Err(GateError::DuplicateSignalField);
        }

        *destination = Some(parse_signal_mask(value)?);
    }

    Ok(SignalStatus {
        caught: caught.ok_or(GateError::MissingSignalField)?,

        blocked: blocked.ok_or(GateError::MissingSignalField)?,

        ignored: ignored.ok_or(GateError::MissingSignalField)?,

        pending: pending.ok_or(GateError::MissingSignalField)?,

        shared_pending: shared_pending.ok_or(GateError::MissingSignalField)?,
    })
}

fn parse_signal_mask(value: &str) -> GateResult<u64> {
    let value = value.trim_matches([' ', '\t']);

    if value.len() != 16 || !value.bytes().all(|byte| byte.is_ascii_hexdigit()) {
        return Err(GateError::InvalidSignalMask);
    }

    u64::from_str_radix(value, 16).map_err(|_| GateError::InvalidSignalMask)
}

// ---------------------------------------------------------------------
// Portable regression tests
// ---------------------------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn bootstrap_requires_distinct_release_signal() {
        let second = SIGUSR2_MASK | SIGTERM_MASK;
        assert_eq!(
            bootstrap_signal_handlers_ready(status(second, 0, 0, 0, 0).as_bytes()),
            Ok(true)
        );
        assert_eq!(
            bootstrap_signal_handlers_ready(status(REQUIRED_SIGNAL_MASK, 0, 0, 0, 0).as_bytes()),
            Ok(false)
        );
        assert_eq!(
            bootstrap_signal_handlers_ready(status(second, 0, 0, SIGUSR2_MASK, 0).as_bytes()),
            Ok(false)
        );
        assert_eq!(
            bootstrap_signal_handlers_ready(status(second, SIGUSR2_MASK, 0, 0, 0).as_bytes()),
            Ok(false)
        );
    }

    fn status(
        caught: u64,
        blocked: u64,
        ignored: u64,
        pending: u64,
        shared_pending: u64,
    ) -> String {
        format!(
            "Name:\tpython3\n\
             SigCgt:\t{caught:016x}\n\
             SigBlk:\t{blocked:016x}\n\
             SigIgn:\t{ignored:016x}\n\
             SigPnd:\t{pending:016x}\n\
             ShdPnd:\t{shared_pending:016x}\n"
        )
    }

    fn command_line() -> Vec<u8> {
        let mut bytes = Vec::new();

        for argument in gate_argv() {
            bytes.extend_from_slice(argument.as_bytes());

            bytes.push(0);
        }

        bytes
    }

    #[test]
    fn preserves_exact_trusted_launcher_arguments() {
        let arguments = gate_argv();

        assert_eq!(arguments.len(), 7,);

        assert_eq!(
            &arguments[..6],
            &[GATE_EXECUTABLE, "-I", "-S", "-B", "-u", "-c",],
        );

        assert_eq!(arguments[6], launcher_source(),);

        assert!(arguments[6].contains("os.execv("));

        assert!(arguments[6].contains("signal.SIGUSR1"));

        assert!(arguments[6].contains(GATE_ENTRY_POINT));
    }

    #[test]
    fn verifies_exact_launcher_command_line() {
        let valid = command_line();

        assert_eq!(verify_gate_command_line(&valid), Ok(()),);

        let mut modified = valid.clone();

        modified[0] = b'x';

        assert_eq!(
            verify_gate_command_line(&modified),
            Err(GateError::InvalidCommandLine),
        );

        let mut truncated = valid.clone();

        truncated.pop();

        assert_eq!(
            verify_gate_command_line(&truncated),
            Err(GateError::InvalidCommandLine),
        );

        let mut extended = valid;

        extended.extend_from_slice(b"unexpected\0");

        assert_eq!(
            verify_gate_command_line(&extended),
            Err(GateError::InvalidCommandLine),
        );
    }

    #[test]
    fn accepts_ready_signal_handlers() {
        let document = status(REQUIRED_SIGNAL_MASK, 0, 0, 0, 0);

        assert_eq!(gate_signal_handlers_ready(document.as_bytes()), Ok(true),);

        // Unrelated caught signals are allowed.
        let document = status(REQUIRED_SIGNAL_MASK | (1 << 1), 0, 0, 0, 0);

        assert_eq!(gate_signal_handlers_ready(document.as_bytes()), Ok(true),);
    }

    #[test]
    fn rejects_unready_control_signals() {
        for document in [
            status(0, 0, 0, 0, 0),
            status(SIGUSR1_MASK, 0, 0, 0, 0),
            status(SIGTERM_MASK, 0, 0, 0, 0),
            status(REQUIRED_SIGNAL_MASK, SIGUSR1_MASK, 0, 0, 0),
            status(REQUIRED_SIGNAL_MASK, 0, SIGTERM_MASK, 0, 0),
            status(REQUIRED_SIGNAL_MASK, 0, 0, SIGUSR1_MASK, 0),
            status(REQUIRED_SIGNAL_MASK, 0, 0, 0, SIGUSR1_MASK),
        ] {
            assert_eq!(gate_signal_handlers_ready(document.as_bytes()), Ok(false),);
        }
    }

    #[test]
    fn rejects_malformed_or_ambiguous_status_evidence() {
        let valid = status(REQUIRED_SIGNAL_MASK, 0, 0, 0, 0);

        let duplicate = format!("{valid}SigCgt:\t0000000000004200\n");

        assert_eq!(
            gate_signal_handlers_ready(duplicate.as_bytes()),
            Err(GateError::DuplicateSignalField),
        );

        assert_eq!(
            gate_signal_handlers_ready(b"Name:\tpython3\n"),
            Err(GateError::MissingSignalField),
        );

        let invalid = valid.replace("0000000000004200", "not-a-mask");

        assert_eq!(
            gate_signal_handlers_ready(invalid.as_bytes()),
            Err(GateError::InvalidSignalMask),
        );

        assert_eq!(
            gate_signal_handlers_ready(&vec![b'x'; MAX_STATUS_BYTES + 1]),
            Err(GateError::StatusDocumentTooLarge),
        );

        assert_eq!(
            gate_signal_handlers_ready(b"\xff\n"),
            Err(GateError::InvalidStatusDocument),
        );
    }
}

// ---------------------------------------------------------------------
// Native Linux acceptance
// ---------------------------------------------------------------------

#[cfg(all(test, target_os = "linux"))]
mod native_tests {
    use super::*;

    use std::fs::File;
    use std::io::Read;
    use std::thread;
    use std::time::{Duration, Instant};

    use rustix::fs::{Mode, OFlags, fstatfs, open, openat};

    use crate::runtime::attempt_cgroup::{MAX_MEMBERSHIP_BYTES, parse_unified_membership};

    use crate::runtime::cgroup_observer::{CgroupObserver, CgroupPath};

    fn read_process_file(process: &File, name: &str, maximum: usize) -> Vec<u8> {
        let descriptor = openat(
            process,
            name,
            OFlags::RDONLY | OFlags::NOFOLLOW | OFlags::CLOEXEC | OFlags::NONBLOCK,
            Mode::empty(),
        )
        .unwrap();

        let file = File::from(descriptor);

        assert_eq!(fstatfs(&file).unwrap().f_type, 0x9fa0,);

        assert!(file.metadata().unwrap().is_file());

        let mut bytes = Vec::new();

        file.take((maximum + 1) as u64)
            .read_to_end(&mut bytes)
            .unwrap();

        assert!(bytes.len() <= maximum);

        bytes
    }

    #[test]
    #[ignore = "requires live trusted launcher in host PID and cgroup namespaces"]
    fn observes_live_reference_gate() {
        let pid = std::env::var("QUANTDESK_TEST_GATE_PID")
            .unwrap()
            .parse::<u32>()
            .unwrap();

        let container_id = std::env::var("QUANTDESK_TEST_GATE_CONTAINER").unwrap();

        let parent_path = std::env::var("QUANTDESK_TEST_GATE_PARENT").unwrap();

        assert!(pid > 0 && pid <= i32::MAX as u32);

        assert_eq!(container_id.len(), 64,);

        assert!(
            container_id
                .bytes()
                .all(|byte| { byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte) })
        );

        let expected_path = CgroupPath::new(&format!("{parent_path}/{container_id}")).unwrap();

        let root = File::from(
            open(
                "/proc",
                OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
                Mode::empty(),
            )
            .unwrap(),
        );

        assert_eq!(fstatfs(&root).unwrap().f_type, 0x9fa0,);

        let process = File::from(
            openat(
                &root,
                pid.to_string().as_str(),
                OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
                Mode::empty(),
            )
            .unwrap(),
        );

        assert_eq!(fstatfs(&process).unwrap().f_type, 0x9fa0,);

        let parent = CgroupObserver::open(CgroupPath::new(&parent_path).unwrap()).unwrap();

        let deadline = Instant::now() + Duration::from_secs(5);

        loop {
            assert!(
                Instant::now() < deadline,
                "Trusted launcher did not become ready"
            );

            let membership = read_process_file(&process, "cgroup", MAX_MEMBERSHIP_BYTES);

            assert_eq!(
                parse_unified_membership(&membership).unwrap(),
                expected_path,
            );

            let command_line = read_process_file(&process, "cmdline", MAX_COMMAND_LINE_BYTES);

            verify_gate_command_line(&command_line).unwrap();

            let status = read_process_file(&process, "status", MAX_STATUS_BYTES);

            if gate_signal_handlers_ready(&status).unwrap() {
                break;
            }

            thread::sleep(Duration::from_millis(20));
        }

        let events = parent.observe().unwrap();

        assert!(events.populated());

        assert!(!events.frozen());

        let membership = read_process_file(&process, "cgroup", MAX_MEMBERSHIP_BYTES);

        assert_eq!(
            parse_unified_membership(&membership).unwrap(),
            expected_path,
        );

        let command_line = read_process_file(&process, "cmdline", MAX_COMMAND_LINE_BYTES);

        verify_gate_command_line(&command_line).unwrap();

        let status = read_process_file(&process, "status", MAX_STATUS_BYTES);

        assert!(gate_signal_handlers_ready(&status).unwrap());

        assert!(Instant::now() < deadline);

        println!("PASS exact trusted launcher command line");

        println!("PASS installed release and cancellation handlers");

        println!("PASS original process descriptor retained");

        println!("PASS native cgroup membership");

        println!("PASS populated attempt parent");

        println!("M05_TRUSTED_REFERENCE_GATE_READY");
    }
}

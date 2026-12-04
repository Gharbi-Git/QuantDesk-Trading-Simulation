//! Phase 6.4E.1 — Controlled reference execution.
//!
//! This checkpoint launches only the trusted reference
//! fixture. General researcher execution remains disabled.
//!
//! Process exit is not equivalent to verified sandbox
//! quiescence, removal or successful finalization.

use std::error::Error;
use std::fmt;
use std::time::{Duration, Instant};

use super::docker_engine::verify_engine;

use super::docker_inspection::{
    InspectionError, InspectionExpectation, ProcessObservation, VerificationRequest,
    verify_container_observation, verify_unstarted_configuration,
};

use super::docker_transport::{DockerTransport, TransportError};

use super::sandbox_lifecycle::{LifecycleError, SandboxLifecycle, SandboxPhase};

const REFERENCE_SOURCE_DIGEST: &str =
    "sha256:cf16c7aaa90d0722350d38da60ecb9f9f539b580ab7d59449ea946d2ce931c45";

const REFERENCE_ENTRY_ID: &str = "main";

const REFERENCE_ENTRY_PATH: &str = "main.py";

const OBSERVATION_INTERVAL: Duration = Duration::from_millis(50);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum StartError {
    InvalidLifecycle,
    ReferenceOnly,
    InvalidBinding,
    Inspection(InspectionError),
    Transport(TransportError),
    Lifecycle(LifecycleError),
    EngineVerificationFailed,
    InvalidStartResponse,
    InvalidObservation,
    LaunchIdentityChanged,
    DeadlineExceeded,
}

impl fmt::Display for StartError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Reference execution failed: {self:?}")
    }
}

impl Error for StartError {}

impl From<InspectionError> for StartError {
    fn from(error: InspectionError) -> Self {
        Self::Inspection(error)
    }
}

impl From<TransportError> for StartError {
    fn from(error: TransportError) -> Self {
        Self::Transport(error)
    }
}

impl From<LifecycleError> for StartError {
    fn from(error: LifecycleError) -> Self {
        Self::Lifecycle(error)
    }
}

pub type StartResult<T> = Result<T, StartError>;

/// An observed process exit.
///
/// This receipt deliberately does not assert that
/// the container is quiescent or safe to remove.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ReferenceExit {
    pub exit_code: i32,
    pub oom_killed: bool,
}

/// Starts a trusted development fixture once and
/// observes the authoritative Docker process state.
///
/// Any uncertain outcome after admission requires
/// reconciliation. No retry or automatic removal occurs.
pub async fn start_reference(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: VerificationRequest<'_>,
    deadline: Instant,
) -> StartResult<ReferenceExit> {
    let specification = request.specification;

    // Reject researcher programs during this checkpoint.
    if !reference_matches(
        specification.source_digest(),
        specification.entry_point_file_id(),
        specification.entry_point_path(),
    ) {
        return Err(StartError::ReferenceOnly);
    }

    // A container can be started only from its
    // independently verified Created lifecycle.
    if lifecycle.phase() != SandboxPhase::Created
        || lifecycle.sandbox() != Some(request.creation.identity())
        || lifecycle.attempt() != specification.attempt()
        || lifecycle.launch_requested()
        || lifecycle.launch_observed()
        || lifecycle.stop_reason().is_some()
    {
        return Err(StartError::InvalidLifecycle);
    }

    let result = start_reference_inner(transport, lifecycle, &request, deadline).await;

    if result.is_err() {
        let _ = lifecycle.mark_uncertain();
    }

    result
}

async fn start_reference_inner(
    transport: &DockerTransport,
    lifecycle: &mut SandboxLifecycle,
    request: &VerificationRequest<'_>,
    deadline: Instant,
) -> StartResult<ReferenceExit> {
    let creation = request.creation;
    let identity = creation.identity();

    check_deadline(deadline)?;

    // Repeat the independent admission checks
    // immediately before recording launch intent.
    let image = verify_unstarted_configuration(transport, lifecycle, request, deadline).await?;

    let engine_id = creation
        .plan()
        .labels()
        .get("io.quantdesk.engine")
        .ok_or(StartError::InvalidBinding)?;

    check_deadline(deadline)?;

    // Record intent before performing the external
    // operation. Never infer that a failed CLI call
    // means Docker did not start the container.
    lifecycle.begin_start()?;

    let response = transport
        .start_created_container(creation, deadline)
        .await?;

    if !response.stderr().is_empty()
        || !valid_start_response(response.stdout(), identity.runtime_id())
    {
        return Err(StartError::InvalidStartResponse);
    }

    let mut observed_start: Option<String> = None;
    let mut observed_pid: Option<u32> = None;

    loop {
        check_deadline(deadline)?;

        // Ensure observations still belong to the
        // expected Docker Engine.
        verify_engine(transport, engine_id, deadline)
            .await
            .map_err(|_| StartError::EngineVerificationFailed)?;

        let output = transport
            .inspect_created_container(creation, deadline)
            .await?;

        if !output.stderr().is_empty() {
            return Err(StartError::InvalidObservation);
        }

        let observation = verify_container_observation(
            output.stdout(),
            InspectionExpectation {
                plan: creation.plan(),
                identity,
                image_environment: image.environment_variables(),
                image_labels: image.image_labels(),
            },
        )?;

        check_deadline(deadline)?;

        // A successful Docker CLI response alone
        // is not sufficient launch evidence.
        let started_at = match &observation {
            ProcessObservation::NeverStarted => {
                return Err(StartError::InvalidObservation);
            }

            ProcessObservation::Running { started_at, .. }
            | ProcessObservation::Exited { started_at, .. } => started_at,
        };

        // Detect a different startup timestamp
        // between observations. A manual restart
        // must not be accepted as the original run.
        if observed_start
            .as_deref()
            .is_some_and(|previous| previous != started_at.as_str())
        {
            return Err(StartError::LaunchIdentityChanged);
        }

        if observed_start.is_none() {
            observed_start = Some(started_at.clone());

            lifecycle.observe_started(identity)?;
        }

        match observation {
            ProcessObservation::Running { pid, .. } => {
                if observed_pid.is_some_and(|previous| previous != pid) {
                    return Err(StartError::LaunchIdentityChanged);
                }

                observed_pid = Some(pid);
            }

            ProcessObservation::Exited {
                exit_code,
                oom_killed,
                ..
            } => {
                lifecycle.observe_process_exit(identity, exit_code)?;

                return Ok(ReferenceExit {
                    exit_code,
                    oom_killed,
                });
            }

            ProcessObservation::NeverStarted => {
                return Err(StartError::InvalidObservation);
            }
        }

        let remaining = deadline.saturating_duration_since(Instant::now());

        if remaining.is_zero() {
            return Err(StartError::DeadlineExceeded);
        }

        tokio::time::sleep(OBSERVATION_INTERVAL.min(remaining)).await;
    }
}

fn reference_matches(digest: &str, entry_id: &str, entry_path: &str) -> bool {
    digest == REFERENCE_SOURCE_DIGEST
        && entry_id == REFERENCE_ENTRY_ID
        && entry_path == REFERENCE_ENTRY_PATH
}

fn valid_start_response(bytes: &[u8], expected_id: &str) -> bool {
    let payload = bytes
        .strip_suffix(b"\r\n")
        .or_else(|| bytes.strip_suffix(b"\n"))
        .unwrap_or(bytes);

    payload == expected_id.as_bytes()
}

fn check_deadline(deadline: Instant) -> StartResult<()> {
    if Instant::now() < deadline {
        Ok(())
    } else {
        Err(StartError::DeadlineExceeded)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn allows_only_the_reference_source_and_entry() {
        assert!(reference_matches(
            REFERENCE_SOURCE_DIGEST,
            "main",
            "main.py",
        ));

        assert!(!reference_matches("sha256:invalid", "main", "main.py",));

        assert!(!reference_matches(
            REFERENCE_SOURCE_DIGEST,
            "analysis",
            "models/analyse_é.py",
        ));

        assert!(!reference_matches(
            REFERENCE_SOURCE_DIGEST,
            "main",
            "empty.py",
        ));
    }

    #[test]
    fn accepts_exact_start_response() {
        let identity = "d".repeat(64);

        for response in [
            identity.clone(),
            format!("{identity}\n"),
            format!("{identity}\r\n"),
        ] {
            assert!(valid_start_response(response.as_bytes(), &identity,));
        }
    }

    #[test]
    fn rejects_ambiguous_start_response() {
        let identity = "d".repeat(64);

        for response in [
            String::new(),
            "e".repeat(64),
            format!(" {identity}"),
            format!("{identity} "),
            format!("{identity}\n\n"),
            format!("{identity}\n{identity}"),
            format!("warning\n{identity}"),
        ] {
            assert!(!valid_start_response(response.as_bytes(), &identity,));
        }

        assert!(!valid_start_response(&[0xff], &identity,));
    }
}

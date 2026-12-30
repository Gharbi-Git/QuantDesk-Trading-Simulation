//! Runtime-independent sandbox operations.
//!
//! Concrete implementations belong to trusted
//! infrastructure, never researcher-authored code.
//!
//! Runtime observations represent claims established
//! by a trusted adapter. These types alone are not
//! operating-system proof.

use std::error::Error;
use std::fmt;
use std::time::Instant;

use super::sandbox_lifecycle::SandboxIdentity;
use super::sandbox_specification::SandboxSpecification;

/// Independently verified runtime state.
///
/// NeverStarted requires evidence that no process
/// launched and no pending launch can still occur.
///
/// ProcessExited does not establish descendant
/// termination.
///
/// Quiescent requires evidence that the entire
/// isolation unit has stopped and cannot execute
/// additional researcher code.
///
/// Removed requires verified absence of the exact
/// sandbox and no pending operation that can
/// recreate or restart it.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RuntimeState {
    NeverStarted,
    Running,
    ProcessExited { exit_code: i32 },
    Quiescent { exit_code: i32 },
    Removed,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RuntimeObservation {
    identity: SandboxIdentity,
    state: RuntimeState,
}

impl RuntimeObservation {
    pub fn new(identity: SandboxIdentity, state: RuntimeState) -> Self {
        Self { identity, state }
    }

    pub fn identity(&self) -> &SandboxIdentity {
        &self.identity
    }

    pub fn state(&self) -> RuntimeState {
        self.state
    }
}

/// Internal runtime operation failures.
///
/// No failure variant independently proves that
/// a previous external side effect did not occur.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RuntimeError {
    Unavailable,
    DeadlineExceeded,
    PolicyMismatch,
    IdentityMismatch,
    UnsupportedOperation,
    UncertainOutcome,
}

impl fmt::Display for RuntimeError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        let message = match self {
            Self::Unavailable => "Sandbox runtime is unavailable.",

            Self::DeadlineExceeded => "Sandbox runtime operation exceeded its deadline.",

            Self::PolicyMismatch => "Sandbox configuration does not satisfy policy.",

            Self::IdentityMismatch => "Sandbox runtime identity does not match.",

            Self::UnsupportedOperation => "Sandbox runtime operation is unsupported.",

            Self::UncertainOutcome => "Sandbox runtime operation outcome is uncertain.",
        };

        formatter.write_str(message)
    }
}

impl Error for RuntimeError {}

pub type RuntimeResult<T> = Result<T, RuntimeError>;

/// Trusted backend for one or more execution sandboxes.
///
/// Implementations must:
///
/// - Bind operations to the complete attempt identity.
/// - Verify sandbox ownership before any side effect.
/// - Respect the supplied monotonic deadline.
/// - Never automatically retry uncertain side effects.
/// - Never execute arbitrary host commands.
/// - Obtain source mounts from trusted prepared resources.
/// - Reject unavailable mandatory isolation controls.
///
/// The caller and adapter must eventually be backed
/// by authenticated authority and an independent
/// watchdog. This synchronous interface does not
/// itself implement either mechanism.
pub trait SandboxRuntime {
    /// Creates an isolated sandbox without starting it.
    ///
    /// The backend must resolve the staged source
    /// from trusted configuration and bind it to
    /// the specification's attempt, digest and
    /// authorized entry point.
    ///
    /// Success must report NeverStarted.
    fn create(
        &mut self,
        specification: &SandboxSpecification,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation>;

    /// Independently verifies the created sandbox.
    ///
    /// The backend must inspect actual configuration,
    /// image identity, source binding, fixed command,
    /// isolation controls and the absence of launch.
    ///
    /// Success must report NeverStarted.
    fn verify_ready(
        &mut self,
        identity: &SandboxIdentity,
        specification: &SandboxSpecification,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation>;

    /// Requests the single permitted launch.
    ///
    /// Before launch, the adapter must revalidate
    /// ownership and mandatory pre-start controls.
    ///
    /// The adapter must not construct a shell
    /// command from the specification.
    ///
    /// A short-lived process may already have exited
    /// by the time this operation returns.
    fn start(
        &mut self,
        identity: &SandboxIdentity,
        specification: &SandboxSpecification,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation>;

    /// Observes the exact identified sandbox.
    ///
    /// This operation must not create, launch,
    /// restart or otherwise mutate the sandbox.
    fn inspect(
        &mut self,
        identity: &SandboxIdentity,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation>;

    /// Requests whole-sandbox termination.
    ///
    /// Must prevent pending launch and stop the
    /// entire isolation unit, not merely one PID.
    ///
    /// A returned Running or ProcessExited state
    /// means termination is not yet verified.
    fn terminate(
        &mut self,
        identity: &SandboxIdentity,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation>;

    /// Removes an independently verified quiescent
    /// or never-started sandbox.
    ///
    /// Implementations must recheck identity and
    /// quiescence before removal.
    ///
    /// Success requires verified absence and must
    /// return Removed.
    ///
    /// Source volumes and staging resources require
    /// separate cleanup evidence.
    fn remove(
        &mut self,
        identity: &SandboxIdentity,
        deadline: Instant,
    ) -> RuntimeResult<RuntimeObservation>;
}

//! Coordinates immutable sandbox specifications,
//! local lifecycle transitions and runtime operations.
//!
//! This supervisor is synchronous and runtime-independent.
//!
//! It does not publish QEC terminal outcomes, authenticate
//! worker claims or independently enforce deadlines.
//!
//! Any uncertain external operation quarantines the
//! lifecycle instead of automatically retrying it.

use std::error::Error;
use std::fmt;
use std::time::Instant;

use super::sandbox_lifecycle::{
    LifecycleError, QuiescenceEvidence, SandboxIdentity, SandboxLifecycle, SandboxPhase, StopReason,
};

use super::sandbox_runtime::{
    RuntimeError, RuntimeObservation, RuntimeResult, RuntimeState, SandboxRuntime,
};

use super::sandbox_specification::SandboxSpecification;

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum SupervisorError {
    Lifecycle(LifecycleError),
    Runtime(RuntimeError),
    DeadlineElapsed,
    UnexpectedObservation,
}

impl fmt::Display for SupervisorError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        match self {
            Self::Lifecycle(error) => {
                write!(formatter, "Sandbox lifecycle error: {error}")
            }

            Self::Runtime(error) => {
                write!(formatter, "Sandbox runtime error: {error}")
            }

            Self::DeadlineElapsed => formatter.write_str("Sandbox operation deadline elapsed."),

            Self::UnexpectedObservation => {
                formatter.write_str("Unexpected sandbox runtime observation.")
            }
        }
    }
}

impl Error for SupervisorError {}

impl From<LifecycleError> for SupervisorError {
    fn from(error: LifecycleError) -> Self {
        Self::Lifecycle(error)
    }
}

pub type SupervisorResult<T> = Result<T, SupervisorError>;

/// Local supervisor for one execution attempt.
///
/// Owns the immutable specification and the lifecycle
/// instance. External callers cannot directly mutate
/// the lifecycle through this interface.
///
/// Global uniqueness, durable records and recovery
/// authority remain separate infrastructure concerns.
#[derive(Debug)]
pub struct SandboxSupervisor<R: SandboxRuntime> {
    specification: SandboxSpecification,
    lifecycle: SandboxLifecycle,
    runtime: R,
}

impl<R: SandboxRuntime> SandboxSupervisor<R> {
    pub fn new(specification: SandboxSpecification, runtime: R) -> Self {
        let lifecycle = SandboxLifecycle::new(specification.attempt().clone());

        Self {
            specification,
            lifecycle,
            runtime,
        }
    }

    pub fn specification(&self) -> &SandboxSpecification {
        &self.specification
    }

    pub fn lifecycle(&self) -> &SandboxLifecycle {
        &self.lifecycle
    }

    /// Creates a single unstarted sandbox.
    ///
    /// Creation intent is recorded before calling
    /// the external backend.
    pub fn prepare(&mut self, deadline: Instant) -> SupervisorResult<()> {
        self.require_phase(&[SandboxPhase::Reserved], "prepare")?;

        self.ensure_budget(deadline)?;

        self.lifecycle.begin_create()?;

        let result = self.runtime.create(&self.specification, deadline);

        let observation = self.accept_runtime_result(result, deadline)?;

        if observation.state() != RuntimeState::NeverStarted {
            return Err(self.quarantine(SupervisorError::UnexpectedObservation));
        }

        let result = self
            .lifecycle
            .observe_created(observation.identity().clone());

        result.map_err(|error| self.quarantine(error.into()))
    }

    /// Independently verifies the sandbox immediately
    /// before recording launch intent and starting it.
    ///
    /// A backend must also revalidate mandatory
    /// pre-start controls when performing start.
    pub fn start(&mut self, deadline: Instant) -> SupervisorResult<()> {
        self.require_phase(&[SandboxPhase::Created], "start")?;

        if self.lifecycle.stop_reason().is_some() {
            return Err(LifecycleError::StopAlreadyLatched.into());
        }

        self.ensure_budget(deadline)?;

        let identity = self.current_identity()?;

        let result = self
            .runtime
            .verify_ready(&identity, &self.specification, deadline);

        let observation = self.accept_runtime_result(result, deadline)?;

        self.verify_observation_identity(&observation)?;

        if observation.state() != RuntimeState::NeverStarted {
            return Err(self.quarantine(SupervisorError::UnexpectedObservation));
        }

        self.ensure_budget(deadline)?;

        self.lifecycle.begin_start()?;

        let result = self.runtime.start(&identity, &self.specification, deadline);

        let observation = self.accept_runtime_result(result, deadline)?;

        self.apply_observation(observation, false)
    }

    /// Observes a launched or stopping sandbox.
    ///
    /// Polling never restarts a process or infers
    /// quiescence merely from main-process exit.
    pub fn poll(&mut self, deadline: Instant) -> SupervisorResult<()> {
        self.require_phase(
            &[
                SandboxPhase::Starting,
                SandboxPhase::Running,
                SandboxPhase::Stopping,
                SandboxPhase::ProcessExited,
            ],
            "poll",
        )?;

        self.ensure_budget(deadline)?;

        let identity = self.current_identity()?;

        let result = self.runtime.inspect(&identity, deadline);

        let observation = self.accept_runtime_result(result, deadline)?;

        let stopping = self.lifecycle.stop_reason().is_some();

        self.apply_observation(observation, stopping)
    }

    /// Latches the first local stop reason and
    /// requests whole-sandbox termination if needed.
    ///
    /// Before creation, no runtime call is required.
    ///
    /// A stop request does not itself establish
    /// successful termination.
    pub fn stop(&mut self, reason: StopReason, deadline: Instant) -> SupervisorResult<StopReason> {
        self.require_phase(
            &[
                SandboxPhase::Reserved,
                SandboxPhase::Created,
                SandboxPhase::Starting,
                SandboxPhase::Running,
                SandboxPhase::Stopping,
                SandboxPhase::ProcessExited,
                SandboxPhase::Quiescent,
            ],
            "stop",
        )?;

        let accepted = self.lifecycle.request_stop(reason)?;

        if self.lifecycle.phase() == SandboxPhase::Reserved {
            self.lifecycle.abort_before_creation()?;

            return Ok(accepted);
        }

        if self.lifecycle.phase() == SandboxPhase::Quiescent {
            return Ok(accepted);
        }

        self.ensure_budget(deadline)?;

        let identity = self.current_identity()?;

        let result = self.runtime.terminate(&identity, deadline);

        let observation = self.accept_runtime_result(result, deadline)?;

        self.apply_observation(observation, true)?;

        Ok(accepted)
    }

    /// Removes only a sandbox with verified
    /// whole-sandbox quiescence.
    ///
    /// Runtime removal must independently verify
    /// the exact sandbox identity and its absence.
    pub fn remove(&mut self, deadline: Instant) -> SupervisorResult<()> {
        self.require_phase(&[SandboxPhase::Quiescent], "remove")?;

        self.ensure_budget(deadline)?;

        let identity = self.current_identity()?;

        self.lifecycle.begin_remove()?;

        let result = self.runtime.remove(&identity, deadline);

        let observation = self.accept_runtime_result(result, deadline)?;

        self.verify_observation_identity(&observation)?;

        if observation.state() != RuntimeState::Removed {
            return Err(self.quarantine(SupervisorError::UnexpectedObservation));
        }

        let result = self.lifecycle.observe_removed(&identity);

        result.map_err(|error| self.quarantine(error.into()))
    }

    fn apply_observation(
        &mut self,
        observation: RuntimeObservation,
        allow_never_started: bool,
    ) -> SupervisorResult<()> {
        self.verify_observation_identity(&observation)?;

        let result = self.apply_runtime_state(&observation, allow_never_started);

        result.map_err(|error| self.quarantine(error))
    }

    fn apply_runtime_state(
        &mut self,
        observation: &RuntimeObservation,
        allow_never_started: bool,
    ) -> SupervisorResult<()> {
        let identity = observation.identity();

        match observation.state() {
            RuntimeState::NeverStarted => {
                if !allow_never_started {
                    return Err(SupervisorError::UnexpectedObservation);
                }

                self.lifecycle
                    .observe_quiescence(identity, QuiescenceEvidence::NeverStarted)?;
            }

            RuntimeState::Running => {
                // Running after a recorded exit is
                // contradictory runtime evidence.
                if self.lifecycle.exit_code().is_some() {
                    return Err(SupervisorError::UnexpectedObservation);
                }

                if !self.lifecycle.launch_observed() {
                    self.lifecycle.observe_started(identity)?;
                } else if !matches!(
                    self.lifecycle.phase(),
                    SandboxPhase::Running | SandboxPhase::Stopping
                ) {
                    return Err(SupervisorError::UnexpectedObservation);
                }
            }

            RuntimeState::ProcessExited { exit_code } => {
                self.lifecycle.observe_process_exit(identity, exit_code)?;
            }

            RuntimeState::Quiescent { exit_code } => {
                // This observation contains two
                // distinct facts: main-process exit
                // and whole-sandbox termination.
                self.lifecycle.observe_process_exit(identity, exit_code)?;

                self.lifecycle
                    .observe_quiescence(identity, QuiescenceEvidence::AllProcessesStopped)?;
            }

            RuntimeState::Removed => {
                // Unexpected disappearance is not
                // ordinary successful cleanup.
                //
                // Removed is accepted only after
                // an explicit removal operation.
                return Err(SupervisorError::UnexpectedObservation);
            }
        }

        Ok(())
    }

    fn current_identity(&self) -> SupervisorResult<SandboxIdentity> {
        self.lifecycle
            .sandbox()
            .cloned()
            .ok_or(SupervisorError::UnexpectedObservation)
    }

    fn verify_observation_identity(
        &mut self,
        observation: &RuntimeObservation,
    ) -> SupervisorResult<()> {
        if self.lifecycle.sandbox() == Some(observation.identity()) {
            Ok(())
        } else {
            Err(self.quarantine(LifecycleError::IdentityMismatch.into()))
        }
    }

    fn require_phase(
        &self,
        phases: &[SandboxPhase],
        operation: &'static str,
    ) -> SupervisorResult<()> {
        if phases.contains(&self.lifecycle.phase()) {
            Ok(())
        } else {
            Err(LifecycleError::InvalidTransition {
                phase: self.lifecycle.phase(),
                operation,
            }
            .into())
        }
    }

    fn ensure_budget(&mut self, deadline: Instant) -> SupervisorResult<()> {
        if Instant::now() < deadline {
            return Ok(());
        }

        if self.lifecycle.phase() == SandboxPhase::Reserved {
            // No external sandbox creation has
            // been requested by this supervisor.
            return Err(SupervisorError::DeadlineElapsed);
        }

        Err(self.quarantine(SupervisorError::DeadlineElapsed))
    }

    fn accept_runtime_result<T>(
        &mut self,
        result: RuntimeResult<T>,
        deadline: Instant,
    ) -> SupervisorResult<T> {
        // An external operation may have performed
        // a side effect before returning an error.
        //
        // Never interpret an error as proof that
        // no side effect occurred.
        match result {
            Ok(value) => {
                self.ensure_budget(deadline)?;

                Ok(value)
            }

            Err(error) => Err(self.quarantine(SupervisorError::Runtime(error))),
        }
    }

    fn quarantine(&mut self, error: SupervisorError) -> SupervisorError {
        let _ = self.lifecycle.mark_uncertain();

        error
    }
}

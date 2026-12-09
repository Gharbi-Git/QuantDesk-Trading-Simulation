//! M05 E6.2b — Native execution watchdog binding.
//!
//! Associates resource accounting with the verified
//! Docker execution child cgroup.
//!
//! The resource baseline must be established before
//! the trusted Python startup gate is released.
//!
//! This component observes execution and records
//! stop decisions. It does not terminate processes,
//! issue Docker mutations or authorize resource removal.

use std::error::Error;
use std::fmt;
use std::sync::Arc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Instant;

use super::cgroup_observer::{CgroupObserver, CgroupObserverError, CgroupPath};

use super::cgroup_resources::ResourceSnapshot;

use super::docker_container::{ContainerCreationReceipt, ContainerLaunchMode};

use super::execution_watchdog::{ExecutionWatchdog, WatchdogError, WatchdogReport};
use super::sandbox_lifecycle::StopReason;

// -----------------------------------------------------
// Errors
// -----------------------------------------------------

#[derive(Debug)]
pub enum NativeWatchdogError {
    InvalidBinding,
    CgroupNotPopulated,
    CgroupFrozen,
    UnexpectedBaselineOom,
    ResourcePolicyMismatch,
    JoinFailed,

    Observation(CgroupObserverError),

    Watchdog(WatchdogError),
}

impl fmt::Display for NativeWatchdogError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Native execution watchdog failed: {self:?}")
    }
}

impl Error for NativeWatchdogError {}

impl From<CgroupObserverError> for NativeWatchdogError {
    fn from(error: CgroupObserverError) -> Self {
        Self::Observation(error)
    }
}

impl From<WatchdogError> for NativeWatchdogError {
    fn from(error: WatchdogError) -> Self {
        Self::Watchdog(error)
    }
}

type NativeWatchdogResult<T> = Result<T, NativeWatchdogError>;

// -----------------------------------------------------
// Historical native watchdog evidence
// -----------------------------------------------------

/// Resource observations associated with a
/// verified execution cgroup.
///
/// These observations are historical evidence,
/// not proof of current cgroup identity,
/// execution success or resource removal.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct NativeWatchdogReport {
    pub baseline: ResourceSnapshot,

    pub final_report: WatchdogReport,
}

// -----------------------------------------------------
// Bound native watchdog
// -----------------------------------------------------

#[derive(Debug)]
pub(super) struct NativeExecutionWatchdog {
    observer: CgroupObserver,

    watchdog: ExecutionWatchdog,

    cancellation: Arc<AtomicBool>,

    baseline: ResourceSnapshot,
}

impl NativeExecutionWatchdog {
    /// Arms the watchdog for the exact native
    /// execution child established by trusted
    /// process-membership observation.
    ///
    /// The caller must retain the original process
    /// and parent identity evidence.
    ///
    /// No researcher-supplied cgroup path may be
    /// accepted by this operation.
    pub(super) fn arm(
        creation: &ContainerCreationReceipt,
        observed_path: &CgroupPath,
        deadline: Instant,
    ) -> NativeWatchdogResult<Self> {
        if creation.plan().launch_mode() != ContainerLaunchMode::GatedReference {
            return Err(NativeWatchdogError::InvalidBinding);
        }

        creation
            .plan()
            .cgroup_plan()
            .verify_membership_path(creation.identity().runtime_id(), observed_path)
            .map_err(|_| NativeWatchdogError::InvalidBinding)?;

        let observer = CgroupObserver::open(observed_path.clone())?;
        if !observer.observe_limits()?.matches_standard() {
            return Err(NativeWatchdogError::ResourcePolicyMismatch);
        }
        Self::arm_observer(observer, deadline)
    }

    /// Arms an already selected pinned observer.
    ///
    /// Production callers must use arm(), which
    /// validates the immutable creation binding.
    fn arm_observer(observer: CgroupObserver, deadline: Instant) -> NativeWatchdogResult<Self> {
        let events = observer.observe()?;

        if !events.populated() {
            return Err(NativeWatchdogError::CgroupNotPopulated);
        }

        if events.frozen() {
            return Err(NativeWatchdogError::CgroupFrozen);
        }

        // The current supervisor accepts a borrowed
        // AtomicBool. Keep a separate owned flag
        // for watchdog observation.
        //
        // The supervisor forwards cancellation
        // when it observes the original request.
        let cancellation = Arc::new(AtomicBool::new(false));

        let watchdog = ExecutionWatchdog::start(deadline, Arc::clone(&cancellation))?;

        // Capture resource evidence before allowing
        // the researcher program to execute.
        let baseline = observer.observe_resources()?;

        // This is a freshly created execution
        // sandbox. Previous OOM-kill events are
        // unexpected before researcher execution.
        if baseline.counters.memory_events.oom_kill != 0
            || baseline
                .counters
                .memory_events
                .oom_group_kill
                .is_some_and(|count| count != 0)
        {
            return Err(NativeWatchdogError::UnexpectedBaselineOom);
        }

        watchdog.submit_snapshot(baseline)?;

        // Recheck that the original cgroup
        // remains populated and unfrozen.
        let events = observer.observe()?;

        if !events.populated() {
            return Err(NativeWatchdogError::CgroupNotPopulated);
        }

        if events.frozen() {
            return Err(NativeWatchdogError::CgroupFrozen);
        }

        Ok(Self {
            observer,
            watchdog,
            cancellation,
            baseline,
        })
    }
    /// Returns the first latched watchdog stop decision.
    ///
    /// Reading the decision does not authorize a mutation.
    pub(super) fn stop_reason(&self) -> NativeWatchdogResult<Option<StopReason>> {
        Ok(self.watchdog.stop_reason()?)
    }

    pub(super) fn note_output_stop(
        &self,
        reason: StopReason,
    ) -> NativeWatchdogResult<(Option<StopReason>, bool)> {
        Ok(self.watchdog.note_output_stop(reason)?)
    }

    /// Forwards cancellation already observed by the supervisor.
    pub(super) fn note_cancellation(&self) {
        self.cancellation.store(true, Ordering::Release);
    }

    /// Submits another observation from the
    /// original pinned execution child cgroup.
    ///
    /// Returns a native observation failure
    /// separately from watchdog state errors.
    ///
    /// The caller must independently determine
    /// whether the execution has already exited
    /// before classifying a read failure as an
    /// infrastructure failure.
    pub(super) fn sample_running(&self) -> NativeWatchdogResult<Option<CgroupObserverError>> {
        // No additional sampling is needed after
        // the watchdog has established a decision.
        if self.watchdog.stop_reason()?.is_some() {
            return Ok(None);
        }

        let snapshot = match self.observer.observe_resources() {
            Ok(snapshot) => snapshot,

            Err(error) => {
                return Ok(Some(error));
            }
        };

        match self.watchdog.submit_snapshot(snapshot) {
            Ok(()) => Ok(None),

            // These cases already preserve a
            // terminal decision in the watchdog.
            Err(
                WatchdogError::Closed
                | WatchdogError::InvalidObservation
                | WatchdogError::CounterRegression,
            ) => Ok(None),

            Err(error) => Err(error.into()),
        }
    }

    /// Records failure to sample an execution
    /// independently confirmed to remain active.
    ///
    /// This must not be used for ordinary cgroup
    /// disappearance after process termination.
    pub(super) fn record_sampling_failure(&self) -> NativeWatchdogResult<()> {
        match self.watchdog.report_sampling_failure() {
            Ok(()) => Ok(()),

            Err(WatchdogError::Closed) => Ok(()),

            Err(error) => Err(error.into()),
        }
    }
    /// Closes the watchdog after terminal observation or an accepted stop decision.
    ///
    /// Joining the native thread is delegated to Tokio's blocking pool.
    /// Historical evidence does not establish process termination or quiescence.
    pub(super) async fn finish(self) -> NativeWatchdogResult<NativeWatchdogReport> {
        let Self {
            watchdog, baseline, ..
        } = self;

        let final_report = tokio::task::spawn_blocking(move || watchdog.finish())
            .await
            .map_err(|_| NativeWatchdogError::JoinFailed)??;

        Ok(NativeWatchdogReport {
            baseline,
            final_report,
        })
    }
}

// -----------------------------------------------------
// Native acceptance
// -----------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    use std::time::Duration;

    use crate::runtime::attempt_cgroup::parse_unified_membership;

    #[tokio::test]
    #[ignore = "requires native host cgroup visibility"]
    async fn observes_bound_watchdog_on_live_cgroup() {
        let membership = std::fs::read("/proc/self/cgroup").unwrap();

        let path = parse_unified_membership(&membership).unwrap();

        let observer = CgroupObserver::open(path).unwrap();

        // Acceptance-only entry point.
        // Production callers additionally verify
        // the Docker creation binding.
        let watchdog = NativeExecutionWatchdog::arm_observer(
            observer,
            Instant::now() + Duration::from_secs(10),
        )
        .unwrap();

        let baseline = watchdog.baseline;

        assert!(baseline.counters.cpu.usage_usec > 0,);

        assert!(baseline.counters.memory_current_bytes > 0,);

        assert!(baseline.counters.pids_current > 0,);

        println!("PASS pinned native resource baseline");

        // Small bounded CPU workload.
        let until = Instant::now() + Duration::from_millis(100);

        while Instant::now() < until {
            std::hint::spin_loop();
        }

        assert!(watchdog.sample_running().unwrap().is_none(),);

        let report = watchdog.finish().await.unwrap();

        assert_eq!(report.baseline, baseline,);

        let latest = report.final_report.last_snapshot.unwrap();

        assert!(latest.observed_from >= baseline.observed_until,);

        assert!(latest.observed_until > baseline.observed_until,);

        assert!(latest.counters.cpu.usage_usec >= baseline.counters.cpu.usage_usec,);

        assert_eq!(report.final_report.stop_reason, None,);

        println!("BASELINE={:?}", baseline.counters,);

        println!("FINAL_COUNTERS={:?}", latest.counters,);

        println!("PASS sequential resource observation");

        println!("PASS watchdog report retained");

        println!("M05_E62B_NATIVE_WATCHDOG_OBSERVATION_OK");
    }
}

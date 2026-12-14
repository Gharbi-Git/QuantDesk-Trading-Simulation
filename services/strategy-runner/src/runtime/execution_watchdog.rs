//! M05 E6.2a — Independent execution watchdog.
//!
//! Runs deadline and cancellation observation on a
//! dedicated native Rust thread.
//!
//! Resource evidence is submitted by trusted
//! infrastructure independently of the watchdog thread.
//!
//! The watchdog never performs Docker operations,
//! blocking kernel reads, process termination or
//! resource cleanup.
//!
//! Stop decisions are immutable once established.
//!
//! A stop decision does not establish termination,
//! quiescence or successful resource cleanup.

use std::error::Error;
use std::fmt;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Condvar, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use super::cgroup_resources::{ResourceCounters, ResourceSnapshot};

use super::sandbox_lifecycle::StopReason;

use super::sandbox_specification::STANDARD_SCRIPT_LIMITS;

const POLL_INTERVAL: Duration = Duration::from_millis(10);

// -----------------------------------------------------
// Errors and final report
// -----------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WatchdogError {
    InvalidDeadline,
    InvalidObservation,
    CounterRegression,
    Closed,
    ThreadSpawnFailed,
    ThreadPanicked,
    StatePoisoned,
}

impl fmt::Display for WatchdogError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Execution watchdog failed: {self:?}")
    }
}

impl Error for WatchdogError {}

pub type WatchdogResult<T> = Result<T, WatchdogError>;

/// Final in-memory watchdog evidence.
///
/// This report describes observed stop decisions.
/// It is not a researcher execution result or
/// independent proof of termination.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct WatchdogReport {
    pub stop_reason: Option<StopReason>,

    pub last_snapshot: Option<ResourceSnapshot>,
}

// -----------------------------------------------------
// Counter consistency
// -----------------------------------------------------

fn optional_counter_nondecreasing(previous: Option<u64>, current: Option<u64>) -> bool {
    match (previous, current) {
        (None, None) => true,

        (Some(previous), Some(current)) => current >= previous,

        // Controller evidence must remain consistent.
        // Missing information is not equivalent to zero.
        _ => false,
    }
}

fn counters_nondecreasing(previous: &ResourceCounters, current: &ResourceCounters) -> bool {
    current.cpu.usage_usec >= previous.cpu.usage_usec
        && current.cpu.user_usec >= previous.cpu.user_usec
        && current.cpu.system_usec >= previous.cpu.system_usec
        && optional_counter_nondecreasing(previous.cpu.nr_periods, current.cpu.nr_periods)
        && optional_counter_nondecreasing(previous.cpu.nr_throttled, current.cpu.nr_throttled)
        && optional_counter_nondecreasing(previous.cpu.throttled_usec, current.cpu.throttled_usec)
        && current.memory_events.low >= previous.memory_events.low
        && current.memory_events.high >= previous.memory_events.high
        && current.memory_events.max >= previous.memory_events.max
        && current.memory_events.oom >= previous.memory_events.oom
        && current.memory_events.oom_kill >= previous.memory_events.oom_kill
        && optional_counter_nondecreasing(
            previous.memory_events.oom_group_kill,
            current.memory_events.oom_group_kill,
        )
        && current.pids_events.max >= previous.pids_events.max
}

/// Detects new OOM termination evidence.
///
/// The presence of a memory-limit event alone
/// does not establish that a process was killed.
fn new_oom_kill(previous: &ResourceCounters, current: &ResourceCounters) -> bool {
    if current.memory_events.oom_kill > previous.memory_events.oom_kill {
        return true;
    }

    match (
        previous.memory_events.oom_group_kill,
        current.memory_events.oom_group_kill,
    ) {
        (Some(previous), Some(current)) => current > previous,

        _ => false,
    }
}

// -----------------------------------------------------
// Deterministic watchdog state
// -----------------------------------------------------

#[derive(Debug)]
struct WatchdogState {
    armed_at: Instant,

    deadline: Instant,

    stop_reason: Option<StopReason>,

    last_snapshot: Option<ResourceSnapshot>,

    finished: bool,
}

impl WatchdogState {
    fn new(armed_at: Instant, deadline: Instant) -> Self {
        Self {
            armed_at,
            deadline,
            stop_reason: None,
            last_snapshot: None,
            finished: false,
        }
    }

    fn is_terminal(&self) -> bool {
        self.finished || self.stop_reason.is_some()
    }

    /// Retains the first observed stop reason.
    fn latch(&mut self, reason: StopReason) {
        if !self.is_terminal() {
            self.stop_reason = Some(reason);
        }
    }

    /// Deadline takes precedence when both deadline
    /// and cancellation are first observed together.
    ///
    /// Once a reason is latched, later observations
    /// never replace it.
    fn tick(&mut self, now: Instant, cancelled: bool) {
        if self.is_terminal() {
            return;
        }

        if now >= self.deadline {
            self.latch(StopReason::DeadlineExceeded);

            return;
        }

        if cancelled {
            self.latch(StopReason::UserCancelled);
        }
    }

    fn submit_snapshot(
        &mut self,
        snapshot: ResourceSnapshot,
        now: Instant,
        cancelled: bool,
    ) -> WatchdogResult<()> {
        self.tick(now, cancelled);

        if self.is_terminal() {
            return Err(WatchdogError::Closed);
        }

        // Reject reversed, future or pre-arm
        // observation timestamps.
        if snapshot.observed_from < self.armed_at
            || snapshot.observed_until < snapshot.observed_from
            || snapshot.observed_until > now
        {
            self.latch(StopReason::InfrastructureFailure);

            return Err(WatchdogError::InvalidObservation);
        }

        if let Some(previous) = self.last_snapshot {
            // Observations must be sequential.
            // Overlapping or replayed observations
            // are not accepted as new evidence.
            if snapshot.observed_from < previous.observed_until
                || snapshot.observed_until <= previous.observed_until
            {
                self.latch(StopReason::InfrastructureFailure);

                return Err(WatchdogError::InvalidObservation);
            }

            if !counters_nondecreasing(&previous.counters, &snapshot.counters) {
                self.latch(StopReason::InfrastructureFailure);

                return Err(WatchdogError::CounterRegression);
            }

            let oom_kill = new_oom_kill(&previous.counters, &snapshot.counters);

            // Preserve the final valid observation
            // before latching a resource decision.
            self.last_snapshot = Some(snapshot);

            if oom_kill {
                self.latch(StopReason::ResourceLimit);
            }

            return Ok(());
        }

        // First observation establishes the baseline.
        //
        // Existing cumulative counters are not
        // interpreted as newly occurring events.
        self.last_snapshot = Some(snapshot);

        Ok(())
    }

    fn sampling_failed(&mut self, now: Instant, cancelled: bool) -> WatchdogResult<()> {
        self.tick(now, cancelled);

        if self.is_terminal() {
            return Err(WatchdogError::Closed);
        }

        self.latch(StopReason::InfrastructureFailure);

        Ok(())
    }

    /// Marks completion reported by trusted
    /// execution supervision.
    ///
    /// Does not independently verify completion.
    fn finish(&mut self, now: Instant, cancelled: bool) {
        self.tick(now, cancelled);

        self.finished = true;
    }

    fn report(&self) -> WatchdogReport {
        WatchdogReport {
            stop_reason: self.stop_reason,

            last_snapshot: self.last_snapshot,
        }
    }
}

// -----------------------------------------------------
// Shared watchdog state
// -----------------------------------------------------

#[derive(Debug)]
struct SharedState {
    state: Mutex<WatchdogState>,

    wake: Condvar,
}

/// Single-use execution watchdog.
///
/// The watchdog thread observes deadline and user
/// cancellation independently of the async runtime.
///
/// It never holds its state lock across filesystem
/// access, Docker commands or external callbacks.
///
/// Trusted callers must retain this owner until
/// verified execution completion or reconciliation.
///
/// Dropping the owner is not execution cancellation.
/// The detached monitoring thread can continue until
/// a stop reason or its bounded deadline is reached.
#[derive(Debug)]
pub struct ExecutionWatchdog {
    shared: Arc<SharedState>,

    cancellation: Arc<AtomicBool>,

    thread: JoinHandle<WatchdogResult<()>>,
}

impl ExecutionWatchdog {
    /// Arms a watchdog with an absolute monotonic
    /// deadline supplied by trusted infrastructure.
    ///
    /// The standard SCRIPT wall-time policy bounds
    /// the maximum permitted watchdog duration.
    ///
    /// An already elapsed deadline produces a
    /// deadline stop decision.
    pub fn start(deadline: Instant, cancellation: Arc<AtomicBool>) -> WatchdogResult<Self> {
        let armed_at = Instant::now();

        let maximum_duration = Duration::from_millis(STANDARD_SCRIPT_LIMITS.wall_time_ms);

        if deadline.saturating_duration_since(armed_at) > maximum_duration {
            return Err(WatchdogError::InvalidDeadline);
        }

        let mut initial = WatchdogState::new(armed_at, deadline);

        initial.tick(armed_at, cancellation.load(Ordering::Acquire));

        let shared = Arc::new(SharedState {
            state: Mutex::new(initial),

            wake: Condvar::new(),
        });

        let worker_shared = Arc::clone(&shared);

        let worker_cancellation = Arc::clone(&cancellation);

        let thread = thread::Builder::new()
            .name("quantdesk-execution-watchdog".to_owned())
            .spawn(move || watchdog_loop(&worker_shared, &worker_cancellation))
            .map_err(|_| WatchdogError::ThreadSpawnFailed)?;

        Ok(Self {
            shared,
            cancellation,
            thread,
        })
    }

    /// Reads the decision established by the
    /// independent watchdog or submitted evidence.
    ///
    /// This method deliberately does not evaluate
    /// the deadline itself.
    pub fn stop_reason(&self) -> WatchdogResult<Option<StopReason>> {
        let state = self
            .shared
            .state
            .lock()
            .map_err(|_| WatchdogError::StatePoisoned)?;

        Ok(state.stop_reason)
    }

    /// Latch a trusted external output-policy decision without replacing the
    /// first accepted watchdog stop. Not accessible to researcher output text.
    #[cfg(target_os = "linux")]
    pub(super) fn note_output_stop(
        &self,
        reason: StopReason,
    ) -> WatchdogResult<(Option<StopReason>, bool)> {
        let mut state = self
            .shared
            .state
            .lock()
            .map_err(|_| WatchdogError::StatePoisoned)?;
        state.tick(Instant::now(), self.cancellation.load(Ordering::Acquire));
        let accepted_output = !state.is_terminal();
        state.latch(reason);
        let accepted = state.stop_reason;
        drop(state);
        self.shared.wake.notify_all();
        Ok((accepted, accepted_output))
    }

    /// Returns the last accepted resource snapshot.
    ///
    /// Missing evidence is preserved as None.
    pub fn last_snapshot(&self) -> WatchdogResult<Option<ResourceSnapshot>> {
        let state = self
            .shared
            .state
            .lock()
            .map_err(|_| WatchdogError::StatePoisoned)?;

        Ok(state.last_snapshot)
    }

    /// Submits trusted resource observation evidence.
    ///
    /// The caller must independently bind all
    /// observations to the same pinned execution
    /// cgroup.
    ///
    /// This method does not perform kernel I/O.
    pub fn submit_snapshot(&self, snapshot: ResourceSnapshot) -> WatchdogResult<()> {
        let result = {
            let mut state = self
                .shared
                .state
                .lock()
                .map_err(|_| WatchdogError::StatePoisoned)?;

            state.submit_snapshot(
                snapshot,
                Instant::now(),
                self.cancellation.load(Ordering::Acquire),
            )
        };

        self.shared.wake.notify_all();

        result
    }

    /// Reports failure to obtain trusted resource
    /// evidence.
    ///
    /// The sampler must call this only for an active
    /// execution whose observation is still required.
    ///
    /// Normal cgroup disappearance after verified
    /// termination must not be submitted as a failure.
    pub fn report_sampling_failure(&self) -> WatchdogResult<()> {
        let result = {
            let mut state = self
                .shared
                .state
                .lock()
                .map_err(|_| WatchdogError::StatePoisoned)?;

            state.sampling_failed(Instant::now(), self.cancellation.load(Ordering::Acquire))
        };

        self.shared.wake.notify_all();

        result
    }

    /// Closes the one-use watchdog and joins its
    /// dedicated monitoring thread.
    ///
    /// The caller must have independently observed
    /// execution completion or transferred unresolved
    /// obligations to trusted reconciliation.
    ///
    /// This method is synchronous and must not be
    /// used as a blocking async-runtime operation.
    ///
    /// Finishing preserves any existing stop reason.
    pub fn finish(self) -> WatchdogResult<WatchdogReport> {
        let report = {
            let mut state = self
                .shared
                .state
                .lock()
                .map_err(|_| WatchdogError::StatePoisoned)?;

            state.finish(Instant::now(), self.cancellation.load(Ordering::Acquire));

            state.report()
        };

        self.shared.wake.notify_all();

        self.thread
            .join()
            .map_err(|_| WatchdogError::ThreadPanicked)??;

        Ok(report)
    }
}

// -----------------------------------------------------
// Independent monitoring thread
// -----------------------------------------------------

fn watchdog_loop(shared: &SharedState, cancellation: &AtomicBool) -> WatchdogResult<()> {
    let mut state = shared
        .state
        .lock()
        .map_err(|_| WatchdogError::StatePoisoned)?;

    loop {
        let now = Instant::now();

        state.tick(now, cancellation.load(Ordering::Acquire));

        if state.is_terminal() {
            return Ok(());
        }

        let remaining = state.deadline.saturating_duration_since(now);

        let wait_duration = POLL_INTERVAL.min(remaining);

        // Waiting releases the mutex. Resource
        // observations can be submitted while
        // this independent thread is sleeping.
        let (next_state, _) = shared
            .wake
            .wait_timeout(state, wait_duration)
            .map_err(|_| WatchdogError::StatePoisoned)?;

        state = next_state;
    }
}

// -----------------------------------------------------
// E6.2a regression tests
// -----------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    use crate::runtime::cgroup_resources::{CpuCounters, MemoryEvents, PidEvents};

    fn new_state(start: Instant) -> WatchdogState {
        WatchdogState::new(start, start + Duration::from_secs(10))
    }

    fn counters() -> ResourceCounters {
        ResourceCounters {
            cpu: CpuCounters {
                usage_usec: 100,
                user_usec: 80,
                system_usec: 20,
                nr_periods: Some(10),
                nr_throttled: Some(1),
                throttled_usec: Some(50),
            },

            memory_current_bytes: 4096,

            memory_events: MemoryEvents {
                low: 0,
                high: 0,
                max: 0,
                oom: 0,
                oom_kill: 0,
                oom_group_kill: Some(0),
            },

            pids_current: 2,

            pids_events: PidEvents { max: 0 },
        }
    }

    fn snapshot(start: Instant, milliseconds: u64) -> ResourceSnapshot {
        let observed_from = start + Duration::from_millis(milliseconds);

        ResourceSnapshot {
            observed_from,

            observed_until: observed_from + Duration::from_millis(1),

            counters: counters(),
        }
    }

    fn submit(state: &mut WatchdogState, snapshot: ResourceSnapshot) -> WatchdogResult<()> {
        state.submit_snapshot(snapshot, snapshot.observed_until, false)
    }

    // ---------------------------------------------
    // Deadline and cancellation policy
    // ---------------------------------------------

    #[test]
    fn deadline_is_inclusive() {
        let start = Instant::now();

        let mut state = new_state(start);

        state.tick(start + Duration::from_millis(9_999), false);

        assert_eq!(state.stop_reason, None,);

        state.tick(start + Duration::from_secs(10), false);

        assert_eq!(state.stop_reason, Some(StopReason::DeadlineExceeded),);
    }

    #[test]
    fn deadline_wins_when_first_observed_with_cancellation() {
        let start = Instant::now();

        let mut state = new_state(start);

        state.tick(start + Duration::from_secs(10), true);

        assert_eq!(state.stop_reason, Some(StopReason::DeadlineExceeded),);
    }

    #[test]
    fn first_stop_reason_cannot_be_overwritten() {
        let start = Instant::now();

        let mut state = new_state(start);

        state.tick(start + Duration::from_secs(1), true);

        assert_eq!(state.stop_reason, Some(StopReason::UserCancelled),);

        state.tick(start + Duration::from_secs(20), true);

        state.latch(StopReason::InfrastructureFailure);

        assert_eq!(state.stop_reason, Some(StopReason::UserCancelled),);
    }

    #[test]
    fn completed_watchdog_cannot_be_reopened() {
        let start = Instant::now();

        let mut state = new_state(start);

        state.finish(start + Duration::from_secs(1), false);

        state.tick(start + Duration::from_secs(20), true);

        assert!(state.is_terminal(),);

        assert_eq!(state.stop_reason, None,);

        assert_eq!(
            submit(&mut state, snapshot(start, 2_000),),
            Err(WatchdogError::Closed),
        );
    }

    // ---------------------------------------------
    // Resource observation policy
    // ---------------------------------------------

    #[test]
    fn ordinary_pressure_does_not_request_termination() {
        let start = Instant::now();

        let mut state = new_state(start);

        submit(&mut state, snapshot(start, 100)).unwrap();

        let mut next = snapshot(start, 200);

        next.counters.cpu.usage_usec = 200;

        next.counters.cpu.user_usec = 150;

        next.counters.cpu.system_usec = 50;

        next.counters.cpu.nr_periods = Some(20);

        next.counters.cpu.nr_throttled = Some(5);

        next.counters.cpu.throttled_usec = Some(100);

        next.counters.memory_events.high = 3;

        next.counters.memory_events.max = 5;

        next.counters.memory_events.oom = 1;

        next.counters.pids_events.max = 7;

        // Gauges can legitimately decrease.
        next.counters.memory_current_bytes = 1024;

        next.counters.pids_current = 1;

        submit(&mut state, next).unwrap();

        assert_eq!(state.stop_reason, None,);

        assert_eq!(state.last_snapshot, Some(next),);
    }

    #[test]
    fn new_oom_kill_latches_resource_limit() {
        let start = Instant::now();

        let mut state = new_state(start);

        submit(&mut state, snapshot(start, 100)).unwrap();

        let mut next = snapshot(start, 200);

        next.counters.memory_events.oom = 1;

        next.counters.memory_events.oom_kill = 1;

        submit(&mut state, next).unwrap();

        assert_eq!(state.stop_reason, Some(StopReason::ResourceLimit),);

        assert_eq!(state.last_snapshot, Some(next),);
    }

    #[test]
    fn new_group_oom_kill_latches_resource_limit() {
        let start = Instant::now();

        let mut state = new_state(start);

        submit(&mut state, snapshot(start, 100)).unwrap();

        let mut next = snapshot(start, 200);

        next.counters.memory_events.oom_group_kill = Some(1);

        submit(&mut state, next).unwrap();

        assert_eq!(state.stop_reason, Some(StopReason::ResourceLimit),);
    }

    #[test]
    fn first_observation_establishes_existing_counter_baseline() {
        let start = Instant::now();

        let mut state = new_state(start);

        let mut first = snapshot(start, 100);

        first.counters.memory_events.oom_kill = 5;

        submit(&mut state, first).unwrap();

        assert_eq!(state.stop_reason, None,);

        let mut next = snapshot(start, 200);

        next.counters.memory_events.oom_kill = 5;

        submit(&mut state, next).unwrap();

        assert_eq!(state.stop_reason, None,);
    }

    #[test]
    fn rejects_regressing_cumulative_counters() {
        let start = Instant::now();

        let mut state = new_state(start);

        let first = snapshot(start, 100);

        submit(&mut state, first).unwrap();

        let mut next = snapshot(start, 200);

        next.counters.cpu.usage_usec = 99;

        assert_eq!(
            submit(&mut state, next,),
            Err(WatchdogError::CounterRegression,),
        );

        assert_eq!(state.stop_reason, Some(StopReason::InfrastructureFailure,),);

        assert_eq!(state.last_snapshot, Some(first),);
    }

    #[test]
    fn rejects_optional_counter_availability_changes() {
        let start = Instant::now();

        let mut state = new_state(start);

        submit(&mut state, snapshot(start, 100)).unwrap();

        let mut next = snapshot(start, 200);

        next.counters.cpu.nr_periods = None;

        assert_eq!(
            submit(&mut state, next,),
            Err(WatchdogError::CounterRegression,),
        );

        assert_eq!(state.stop_reason, Some(StopReason::InfrastructureFailure,),);
    }

    #[test]
    fn rejects_invalid_observation_timestamps() {
        let start = Instant::now();

        let normal = snapshot(start, 100);

        let reversed = ResourceSnapshot {
            observed_from: normal.observed_until,

            observed_until: normal.observed_from,

            counters: normal.counters,
        };

        let pre_arm = ResourceSnapshot {
            observed_from: start - Duration::from_millis(1),

            observed_until: start,

            counters: normal.counters,
        };

        for invalid in [reversed, pre_arm] {
            let mut state = new_state(start);

            assert_eq!(
                state.submit_snapshot(invalid, normal.observed_until, false,),
                Err(WatchdogError::InvalidObservation,),
            );

            assert_eq!(state.stop_reason, Some(StopReason::InfrastructureFailure,),);
        }

        // A future observation is also invalid.
        let mut state = new_state(start);

        assert_eq!(
            state.submit_snapshot(normal, start, false,),
            Err(WatchdogError::InvalidObservation,),
        );
    }

    #[test]
    fn rejects_replayed_and_overlapping_observations() {
        let start = Instant::now();

        let first = snapshot(start, 100);

        let overlap = ResourceSnapshot {
            observed_from: first.observed_from,

            observed_until: first.observed_until + Duration::from_millis(1),

            counters: first.counters,
        };

        for invalid in [first, overlap] {
            let mut state = new_state(start);

            submit(&mut state, first).unwrap();

            assert_eq!(
                submit(&mut state, invalid,),
                Err(WatchdogError::InvalidObservation,),
            );

            assert_eq!(state.stop_reason, Some(StopReason::InfrastructureFailure,),);
        }
    }

    #[test]
    fn explicit_sampling_failure_is_latched() {
        let start = Instant::now();

        let mut state = new_state(start);

        state
            .sampling_failed(start + Duration::from_millis(100), false)
            .unwrap();

        assert_eq!(state.stop_reason, Some(StopReason::InfrastructureFailure,),);

        state.tick(start + Duration::from_secs(20), true);

        assert_eq!(state.stop_reason, Some(StopReason::InfrastructureFailure,),);
    }

    // ---------------------------------------------
    // Genuine independent thread tests
    // ---------------------------------------------

    fn await_stop(watchdog: &ExecutionWatchdog) -> StopReason {
        let timeout = Instant::now() + Duration::from_secs(3);

        loop {
            if let Some(reason) = watchdog.stop_reason().unwrap() {
                return reason;
            }

            assert!(
                Instant::now() < timeout,
                "Independent watchdog failed to latch stop",
            );

            thread::sleep(Duration::from_millis(5));
        }
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn output_stop_preserves_first_accepted_reason() {
        let watchdog = ExecutionWatchdog::start(
            Instant::now() + Duration::from_secs(5),
            Arc::new(AtomicBool::new(false)),
        )
        .unwrap();
        assert_eq!(
            watchdog
                .note_output_stop(StopReason::ResourceLimit)
                .unwrap(),
            (Some(StopReason::ResourceLimit), true)
        );
        assert_eq!(
            watchdog
                .note_output_stop(StopReason::InfrastructureFailure)
                .unwrap(),
            (Some(StopReason::ResourceLimit), false)
        );
        assert_eq!(
            watchdog.finish().unwrap().stop_reason,
            Some(StopReason::ResourceLimit)
        );
        let watchdog = ExecutionWatchdog::start(
            Instant::now() + Duration::from_secs(5),
            Arc::new(AtomicBool::new(true)),
        )
        .unwrap();
        assert_eq!(
            watchdog
                .note_output_stop(StopReason::ResourceLimit)
                .unwrap(),
            (Some(StopReason::UserCancelled), false)
        );
        assert_eq!(
            watchdog.finish().unwrap().stop_reason,
            Some(StopReason::UserCancelled)
        );
    }

    #[test]
    fn independent_thread_observes_deadline_without_resource_input() {
        let cancellation = Arc::new(AtomicBool::new(false));

        let watchdog =
            ExecutionWatchdog::start(Instant::now() + Duration::from_millis(100), cancellation)
                .unwrap();

        // No resource sample is submitted.
        //
        // stop_reason() only reads state; it does
        // not perform deadline evaluation.
        assert_eq!(await_stop(&watchdog), StopReason::DeadlineExceeded,);

        let report = watchdog.finish().unwrap();

        assert_eq!(report.stop_reason, Some(StopReason::DeadlineExceeded,),);

        assert_eq!(report.last_snapshot, None,);

        println!("PASS independent wall-clock deadline");
    }

    #[test]
    fn independent_thread_observes_user_cancellation() {
        let cancellation = Arc::new(AtomicBool::new(false));

        let watchdog = ExecutionWatchdog::start(
            Instant::now() + Duration::from_secs(10),
            Arc::clone(&cancellation),
        )
        .unwrap();

        cancellation.store(true, Ordering::Release);

        assert_eq!(await_stop(&watchdog), StopReason::UserCancelled,);

        let report = watchdog.finish().unwrap();

        assert_eq!(report.stop_reason, Some(StopReason::UserCancelled,),);

        println!("PASS independent cancellation observation");
    }

    #[test]
    fn normal_completion_wakes_and_joins_watchdog() {
        let cancellation = Arc::new(AtomicBool::new(false));

        let watchdog =
            ExecutionWatchdog::start(Instant::now() + Duration::from_secs(10), cancellation)
                .unwrap();

        let report = watchdog.finish().unwrap();

        assert_eq!(report.stop_reason, None,);

        assert_eq!(report.last_snapshot, None,);

        println!("PASS explicit watchdog completion and join");
    }

    #[test]
    fn rejects_deadline_above_standard_script_policy() {
        let cancellation = Arc::new(AtomicBool::new(false));

        let deadline = Instant::now() + Duration::from_secs(61);

        assert!(matches!(
            ExecutionWatchdog::start(deadline, cancellation,),
            Err(WatchdogError::InvalidDeadline,),
        ));
    }

    #[test]
    fn already_elapsed_deadline_is_latched_immediately() {
        let cancellation = Arc::new(AtomicBool::new(false));

        let watchdog = ExecutionWatchdog::start(Instant::now(), cancellation).unwrap();

        assert_eq!(
            watchdog.stop_reason().unwrap(),
            Some(StopReason::DeadlineExceeded,),
        );

        let report = watchdog.finish().unwrap();

        assert_eq!(report.stop_reason, Some(StopReason::DeadlineExceeded,),);
    }
}

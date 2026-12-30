// Complete replacement: lease_guard.rs

//! Local conservative split lease timer.
//!
//! Computation authority and resource ownership authority are independent.
//! Expiry/revocation of computation authority is irreversible, but does not
//! immediately revoke the worker's authority to reconcile and clean up
//! resources belonging to the attempt.
//!
//! A native watchdog still owns actual process termination and verified
//! cleanup. This guard provides conservative local authorization only.

use std::{
    sync::{
        Arc, Condvar, Mutex, MutexGuard,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
    time::Instant,
};

struct State {
    /// Computation authorization. None means execution is not authorized.
    execution_deadline: Option<Instant>,

    /// Independent authority to retain and reconcile native resources.
    ownership_deadline: Instant,

    closed: bool,

    /// Computation authorization expired or was irreversibly lost.
    execution_lost: bool,

    /// Resource ownership authority expired or was irreversibly lost.
    ownership_lost: bool,

    /// Explicit execution stop. This does not revoke ownership.
    stopped: bool,

    /// Legacy single-deadline mode is retained for existing callers.
    split: bool,
}

struct Shared {
    state: Mutex<State>,
    wake: Condvar,

    /// Cancellation signal for computation.
    cancelled: AtomicBool,

    /// Independent cancellation signal for ownership.
    ownership_cancelled: AtomicBool,

    stopped: AtomicBool,

    #[cfg(target_os = "linux")]
    start: Mutex<Option<super::contracts::NativeProcessObservation>>,
}

fn mark_execution_lost(shared: &Shared, state: &mut State) {
    state.execution_lost = true;
    shared.cancelled.store(true, Ordering::Release);
}

fn mark_ownership_lost(shared: &Shared, state: &mut State) {
    state.ownership_lost = true;
    state.execution_lost = true;

    shared.cancelled.store(true, Ordering::Release);
    shared.ownership_cancelled.store(true, Ordering::Release);
}

/// Read-only native release authorization.
///
/// This permit authorizes computation/gate release only.
/// It cannot renew either authority or restore revoked execution.
#[cfg(target_os = "linux")]
#[derive(Clone)]
pub(crate) struct LeasePermit {
    shared: Arc<Shared>,
    launch_journal: Option<(Arc<super::journal::Journal>, super::contracts::Record)>,
}

#[cfg(target_os = "linux")]
impl LeasePermit {
    // Do not hold the lease lock during fsync. Native expiry remains independent.
    pub(crate) async fn persist_launch_intent(&self) -> Result<(), String> {
        let Some((journal, record)) = self.launch_journal.clone() else {
            return Ok(());
        };
        tokio::task::spawn_blocking(move || journal.record_launch_intent(&record))
            .await
            .map_err(|_| "launch intent persistence task failed")?
    }

    pub(crate) async fn persist_launch_ack(&self) -> Result<(), String> {
        let Some((journal, record)) = self.launch_journal.clone() else {
            return Ok(());
        };
        tokio::task::spawn_blocking(move || journal.record_launch_ack(&record))
            .await
            .map_err(|_| "launch acknowledgement persistence task failed")?
    }

    pub(crate) fn authorize_dispatch(
        &self,
        requested_deadline: Instant,
    ) -> Option<OwnershipDispatchGuard<'_>> {
        let mut state = self.shared.state.lock().ok()?;
        if state.closed
            || state.execution_lost
            || state.stopped
            || state.ownership_lost
            || self.shared.cancelled.load(Ordering::Acquire)
        {
            return None;
        }
        let now = Instant::now();
        if now >= state.ownership_deadline {
            mark_ownership_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return None;
        }
        let execution = state.execution_deadline?;
        if now >= execution {
            mark_execution_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return None;
        }
        let deadline = requested_deadline
            .min(execution)
            .min(state.ownership_deadline);
        if now >= deadline {
            return None;
        }
        Some(OwnershipDispatchGuard {
            _state: state,
            deadline,
        })
    }

    pub(crate) fn observe_start(&self, observation: super::contracts::NativeProcessObservation) {
        if let Ok(mut slot) = self.shared.start.lock()
            && slot.is_none()
        {
            *slot = Some(observation);
        }
    }

    pub(crate) fn acknowledgement_valid(&self, dispatched_deadline: Instant) -> bool {
        Instant::now() < dispatched_deadline && self.deadline().is_some()
    }

    pub(crate) fn deadline(&self) -> Option<Instant> {
        let mut state = self.shared.state.lock().ok()?;

        if state.closed
            || state.execution_lost
            || state.stopped
            || self.shared.cancelled.load(Ordering::Acquire)
        {
            return None;
        }

        let deadline = state.execution_deadline?;

        if Instant::now() >= deadline {
            mark_execution_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return None;
        }

        Some(deadline)
    }
}

/// Holds the ownership state lock across the final authorization check and
/// the local Docker-client spawn.
///
/// Revocation and renewal use the same lock. Consequently, a revocation that
/// wins the lock prevents dispatch; a dispatch that wins the lock is
/// considered already dispatched before revocation can take effect.
pub(crate) struct OwnershipDispatchGuard<'a> {
    _state: MutexGuard<'a, State>,
    deadline: Instant,
}

impl OwnershipDispatchGuard<'_> {
    /// Absolute deadline to use for the dispatched local Docker operation.
    /// It never exceeds the ownership grant or the caller's requested budget.
    pub(crate) fn deadline(&self) -> Instant {
        self.deadline
    }
}

/// Read-only resource ownership authorization.
///
/// Unlike LeasePermit, this remains usable after computation has been
/// stopped or expired, provided the independent ownership deadline remains
/// valid.
#[derive(Clone)]
pub(crate) struct OwnershipPermit {
    shared: Arc<Shared>,
}

impl OwnershipPermit {
    /// Atomically authorizes one local Docker-client dispatch.
    ///
    /// The returned guard must be held until Command::spawn has returned.
    /// This serializes the final authorization check with ownership revocation
    /// and prevents a check-then-spawn race.
    pub(crate) fn authorize_dispatch(
        &self,
        requested_deadline: Instant,
    ) -> Option<OwnershipDispatchGuard<'_>> {
        let mut state = self.shared.state.lock().ok()?;

        if state.closed
            || state.ownership_lost
            || self.shared.ownership_cancelled.load(Ordering::Acquire)
        {
            return None;
        }

        let now = Instant::now();

        if now >= state.ownership_deadline {
            mark_ownership_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return None;
        }

        let deadline = requested_deadline.min(state.ownership_deadline);

        if now >= deadline {
            return None;
        }

        Some(OwnershipDispatchGuard {
            _state: state,
            deadline,
        })
    }

    #[cfg(any(target_os = "linux", test))]
    pub(crate) fn deadline(&self) -> Option<Instant> {
        let mut state = self.shared.state.lock().ok()?;

        if state.closed
            || state.ownership_lost
            || self.shared.ownership_cancelled.load(Ordering::Acquire)
        {
            return None;
        }

        let deadline = state.ownership_deadline;

        if Instant::now() >= deadline {
            mark_ownership_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return None;
        }

        Some(deadline)
    }
}

pub struct LeaseGuard {
    shared: Arc<Shared>,
    thread: Option<JoinHandle<()>>,
    #[cfg(target_os = "linux")]
    launch_journal: Option<(Arc<super::journal::Journal>, super::contracts::Record)>,
}

impl LeaseGuard {
    /// Legacy constructor.
    ///
    /// Both authorities share the same deadline. Retained temporarily so
    /// existing worker call sites remain source-compatible.
    pub fn new(deadline: Instant) -> Result<Self, String> {
        Self::build(Some(deadline), deadline, false)
    }

    /// Split-authority constructor.
    ///
    /// execution_deadline:
    ///   Some(deadline) = computation is authorized.
    ///   None           = computation is not authorized.
    ///
    /// ownership_deadline:
    ///   Independent deadline for native resource ownership and cleanup.
    ///
    /// Stop-only and finalize-only grants must use None for execution.
    pub fn new_split(
        execution_deadline: Option<Instant>,
        ownership_deadline: Instant,
    ) -> Result<Self, String> {
        Self::build(execution_deadline, ownership_deadline, true)
    }

    fn build(
        execution_deadline: Option<Instant>,
        ownership_deadline: Instant,
        split: bool,
    ) -> Result<Self, String> {
        let now = Instant::now();

        if ownership_deadline <= now {
            return Err("ownership lease expired".into());
        }

        if let Some(deadline) = execution_deadline {
            if deadline <= now {
                return Err("execution lease expired".into());
            }

            if deadline > ownership_deadline {
                return Err("execution deadline exceeds ownership deadline".into());
            }
        }

        let execution_unavailable = execution_deadline.is_none();

        let shared = Arc::new(Shared {
            state: Mutex::new(State {
                execution_deadline,
                ownership_deadline,
                closed: false,
                execution_lost: false,
                ownership_lost: false,
                stopped: execution_unavailable,
                split,
            }),
            wake: Condvar::new(),
            cancelled: AtomicBool::new(execution_unavailable),
            ownership_cancelled: AtomicBool::new(false),
            stopped: AtomicBool::new(execution_unavailable),

            #[cfg(target_os = "linux")]
            start: Mutex::new(None),
        });

        let timer = shared.clone();

        let handle = thread::Builder::new()
            .name("qd-split-lease-expiry".into())
            .spawn(move || {
                let Ok(mut state) = timer.state.lock() else {
                    timer.cancelled.store(true, Ordering::Release);
                    timer.ownership_cancelled.store(true, Ordering::Release);
                    return;
                };

                loop {
                    if state.closed {
                        break;
                    }

                    let now = Instant::now();

                    // Computation expiry is observed independently.
                    // A stop or previous loss cannot be reversed.
                    if !state.stopped
                        && !state.execution_lost
                        && state
                            .execution_deadline
                            .is_some_and(|deadline| now >= deadline)
                    {
                        mark_execution_lost(&timer, &mut state);
                    }

                    // Ownership expiry is observed independently.
                    if !state.ownership_lost && now >= state.ownership_deadline {
                        mark_ownership_lost(&timer, &mut state);
                    }

                    // Once ownership expires, neither authority remains.
                    if state.ownership_lost {
                        break;
                    }

                    // Wait for the next active deadline.
                    let next_deadline = if !state.stopped && !state.execution_lost {
                        match state.execution_deadline {
                            Some(execution) => execution.min(state.ownership_deadline),
                            None => state.ownership_deadline,
                        }
                    } else {
                        state.ownership_deadline
                    };

                    let remaining = next_deadline.saturating_duration_since(Instant::now());

                    if remaining.is_zero() {
                        continue;
                    }

                    match timer.wake.wait_timeout(state, remaining) {
                        Ok((next, _)) => state = next,
                        Err(_) => {
                            timer.cancelled.store(true, Ordering::Release);
                            timer.ownership_cancelled.store(true, Ordering::Release);
                            break;
                        }
                    }
                }
            })
            .map_err(|_| "lease timer startup failed")?;

        Ok(Self {
            shared,
            thread: Some(handle),
            #[cfg(target_os = "linux")]
            launch_journal: None,
        })
    }

    #[cfg(target_os = "linux")]
    pub(crate) fn bind_launch_journal(
        &mut self,
        journal: Arc<super::journal::Journal>,
        record: super::contracts::Record,
    ) {
        self.launch_journal = Some((journal, record));
    }

    #[cfg(target_os = "linux")]
    pub(crate) fn permit(&self) -> LeasePermit {
        LeasePermit {
            shared: self.shared.clone(),
            launch_journal: self.launch_journal.clone(),
        }
    }

    #[cfg(any(target_os = "linux", test))]
    pub(crate) fn ownership_permit(&self) -> OwnershipPermit {
        OwnershipPermit {
            shared: self.shared.clone(),
        }
    }

    #[cfg(target_os = "linux")]
    pub(crate) fn start_observation(&self) -> Option<super::contracts::NativeProcessObservation> {
        self.shared.start.lock().ok()?.clone()
    }

    /// Cancellation signal for normal computation.
    pub fn cancellation(&self) -> &AtomicBool {
        &self.shared.cancelled
    }

    /// Independent cancellation signal for ownership operations.
    pub fn ownership_cancellation(&self) -> &AtomicBool {
        &self.shared.ownership_cancelled
    }

    /// Whether computation was explicitly stopped.
    pub fn stopped(&self) -> bool {
        self.shared.stopped.load(Ordering::Acquire)
    }

    /// Whether computation authority has expired or been irreversibly lost.
    pub fn lost(&self) -> bool {
        match self.shared.state.lock() {
            Ok(mut state) => {
                if !state.stopped
                    && !state.execution_lost
                    && state
                        .execution_deadline
                        .is_some_and(|deadline| Instant::now() >= deadline)
                {
                    mark_execution_lost(&self.shared, &mut state);
                    self.shared.wake.notify_all();
                }

                state.execution_lost
            }
            Err(_) => true,
        }
    }

    /// Whether resource ownership authority has expired or been lost.
    pub fn ownership_lost(&self) -> bool {
        match self.shared.state.lock() {
            Ok(mut state) => {
                if !state.ownership_lost && Instant::now() >= state.ownership_deadline {
                    mark_ownership_lost(&self.shared, &mut state);
                    self.shared.wake.notify_all();
                }

                state.ownership_lost
            }
            Err(_) => true,
        }
    }

    /// Returns the current computation deadline when computation remains
    /// authorized.
    pub fn execution_deadline(&self) -> Option<Instant> {
        if self.stopped() || self.lost() {
            return None;
        }

        let state = self.shared.state.lock().ok()?;

        if state.closed {
            return None;
        }

        state.execution_deadline
    }

    /// Returns the current ownership deadline while ownership remains valid.
    pub fn ownership_deadline(&self) -> Option<Instant> {
        if self.ownership_lost() {
            return None;
        }

        let state = self.shared.state.lock().ok()?;

        if state.closed {
            return None;
        }

        Some(state.ownership_deadline)
    }

    /// Legacy renewal.
    ///
    /// In legacy mode, both deadlines are renewed together.
    /// After an explicit stop, only ownership can be extended.
    ///
    /// Split-mode guards must use renew_split().
    pub fn renew(&self, deadline: Instant) -> Result<(), String> {
        let mut state = self
            .shared
            .state
            .lock()
            .map_err(|_| "lease state poisoned")?;

        let now = Instant::now();

        if state.closed {
            return Err("lease guard closed".into());
        }

        if state.split {
            return Err("split lease requires explicit ownership renewal".into());
        }

        if state.ownership_lost || now >= state.ownership_deadline {
            mark_ownership_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return Err("expired ownership cannot revive".into());
        }

        if deadline <= now {
            return Err("renewal deadline already expired".into());
        }

        // If computation has already expired, do not revive it.
        if !state.stopped
            && !state.execution_lost
            && state
                .execution_deadline
                .is_some_and(|current| now >= current)
        {
            mark_execution_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return Err("expired execution lease cannot revive".into());
        }

        if state.execution_lost && !state.stopped {
            return Err("lost execution lease cannot revive".into());
        }

        if state.stopped {
            // Explicit stop is sticky. Renewal can only extend ownership.
            state.ownership_deadline = deadline;
        } else {
            state.execution_deadline = Some(deadline);
            state.ownership_deadline = deadline;
        }

        self.shared.wake.notify_all();
        Ok(())
    }

    /// Explicit split-authority renewal.
    ///
    /// Some(execution_deadline):
    ///   Renew computation and ownership together.
    ///
    /// None:
    ///   Preserve/enter cleanup-only authority.
    ///
    /// A stopped, expired or revoked execution grant can never be restored.
    /// Ownership may still be renewed while its previous grant remains valid.
    pub fn renew_split(
        &self,
        execution_deadline: Option<Instant>,
        ownership_deadline: Instant,
    ) -> Result<(), String> {
        let mut state = self
            .shared
            .state
            .lock()
            .map_err(|_| "lease state poisoned")?;

        let now = Instant::now();

        if state.closed {
            return Err("lease guard closed".into());
        }

        if state.ownership_lost || now >= state.ownership_deadline {
            mark_ownership_lost(&self.shared, &mut state);
            self.shared.wake.notify_all();
            return Err("expired ownership cannot revive".into());
        }

        if ownership_deadline <= now {
            return Err("renewed ownership deadline already expired".into());
        }

        // Detect execution expiry even if the timer thread has not yet run.
        if !state.stopped
            && !state.execution_lost
            && state
                .execution_deadline
                .is_some_and(|deadline| now >= deadline)
        {
            mark_execution_lost(&self.shared, &mut state);
        }

        let computation_revoked = state.stopped || state.execution_lost;

        if computation_revoked && execution_deadline.is_some() {
            return Err("revoked execution authority cannot be restored".into());
        }

        if let Some(deadline) = execution_deadline {
            if deadline <= now {
                mark_execution_lost(&self.shared, &mut state);
                self.shared.wake.notify_all();
                return Err("renewed execution deadline already expired".into());
            }

            if deadline > ownership_deadline {
                return Err("execution deadline exceeds ownership deadline".into());
            }
        }

        // Commit both independently validated grants.
        state.execution_deadline = execution_deadline;
        state.ownership_deadline = ownership_deadline;
        state.split = true;

        if execution_deadline.is_none() {
            // STOP_ONLY / FINALIZE_ONLY.
            // Computation is permanently disabled, ownership remains active.
            state.stopped = true;
            self.shared.stopped.store(true, Ordering::Release);
            self.shared.cancelled.store(true, Ordering::Release);
        }

        self.shared.wake.notify_all();
        Ok(())
    }

    /// Irreversibly stop normal computation.
    ///
    /// Resource ownership remains valid until its independent deadline.
    pub fn stop(&self) {
        if let Ok(mut state) = self.shared.state.lock() {
            state.stopped = true;
            self.shared.stopped.store(true, Ordering::Release);
            self.shared.cancelled.store(true, Ordering::Release);
        } else {
            self.shared.stopped.store(true, Ordering::Release);
            self.shared.cancelled.store(true, Ordering::Release);
        }

        self.shared.wake.notify_all();
    }

    /// Irreversibly lose computation authority.
    ///
    /// This does not immediately revoke resource ownership.
    pub fn lose(&self) {
        if let Ok(mut state) = self.shared.state.lock() {
            mark_execution_lost(&self.shared, &mut state);
        } else {
            self.shared.cancelled.store(true, Ordering::Release);
        }

        self.shared.wake.notify_all();
    }

    /// Irreversibly lose all authority, including resource ownership.
    pub fn lose_ownership(&self) {
        // Acquire the same lock held by OwnershipDispatchGuard. Do not publish
        // the revocation atomics before acquiring it: doing so would allow a
        // revocation to race between the dispatcher's final check and spawn.
        if let Ok(mut state) = self.shared.state.lock() {
            mark_ownership_lost(&self.shared, &mut state);
        } else {
            // A poisoned authorization lock is fail-closed. Dispatch cannot
            // acquire the lock either, and all observers see ownership lost.
            self.shared.cancelled.store(true, Ordering::Release);
            self.shared
                .ownership_cancelled
                .store(true, Ordering::Release);
        }

        self.shared.wake.notify_all();
    }
}

impl Drop for LeaseGuard {
    fn drop(&mut self) {
        if let Ok(mut state) = self.shared.state.lock() {
            state.closed = true;
        }

        self.shared.wake.notify_all();

        if let Some(handle) = self.thread.take() {
            let _ = handle.join();
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    fn wait_for(flag: &AtomicBool, timeout: Duration) -> bool {
        let end = Instant::now() + timeout;

        while !flag.load(Ordering::Acquire) && Instant::now() < end {
            thread::sleep(Duration::from_millis(5));
        }

        flag.load(Ordering::Acquire)
    }

    #[test]
    fn expiry_is_independent_and_cannot_revive() {
        let guard = LeaseGuard::new(Instant::now() + Duration::from_millis(40)).unwrap();

        assert!(wait_for(guard.cancellation(), Duration::from_secs(2)));

        assert!(guard.lost());
        assert!(guard.ownership_lost());

        assert!(
            guard
                .renew(Instant::now() + Duration::from_secs(1))
                .is_err()
        );
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn gate_permit_uses_current_lease_and_cannot_release_after_stop() {
        let first = Instant::now() + Duration::from_secs(3);
        let guard = LeaseGuard::new(first).unwrap();
        let permit = guard.permit();

        assert_eq!(permit.deadline(), Some(first));

        let later = first + Duration::from_secs(4);

        guard.renew(later).unwrap();

        assert_eq!(permit.deadline(), Some(later));
        assert!(permit.acknowledgement_valid(first));
        assert!(!permit.acknowledgement_valid(Instant::now()));

        guard.stop();

        assert_eq!(permit.deadline(), None);

        guard.renew(later + Duration::from_secs(1)).unwrap();

        assert_eq!(permit.deadline(), None);
        assert!(!permit.acknowledgement_valid(later));
    }

    #[test]
    fn valid_renewal_extends_and_stop_is_sticky() {
        let first = Instant::now() + Duration::from_secs(2);
        let guard = LeaseGuard::new(first).unwrap();

        guard.renew(first + Duration::from_secs(4)).unwrap();

        assert!(!guard.lost());

        guard.stop();

        guard.renew(first + Duration::from_secs(5)).unwrap();

        assert!(guard.stopped());
        assert!(guard.cancellation().load(Ordering::Acquire));
    }

    #[test]
    fn execution_expiry_does_not_expire_ownership() {
        let execution = Instant::now() + Duration::from_millis(60);
        let ownership = Instant::now() + Duration::from_millis(700);

        let guard = LeaseGuard::new_split(Some(execution), ownership).unwrap();

        let ownership_permit = guard.ownership_permit();

        assert!(wait_for(guard.cancellation(), Duration::from_secs(2)));

        assert!(guard.lost());
        assert!(!guard.ownership_lost());

        assert!(ownership_permit.deadline().is_some());

        assert!(!guard.ownership_cancellation().load(Ordering::Acquire));

        assert!(wait_for(
            guard.ownership_cancellation(),
            Duration::from_secs(2)
        ));

        assert!(guard.ownership_lost());
        assert_eq!(ownership_permit.deadline(), None);
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn stop_only_preserves_ownership_but_never_computation() {
        let ownership = Instant::now() + Duration::from_secs(3);

        let guard = LeaseGuard::new_split(None, ownership).unwrap();

        let execution_permit = guard.permit();
        let ownership_permit = guard.ownership_permit();

        assert!(guard.stopped());
        assert!(guard.cancellation().load(Ordering::Acquire));

        assert_eq!(execution_permit.deadline(), None);
        assert_eq!(ownership_permit.deadline(), Some(ownership));

        assert!(!guard.ownership_lost());
        assert!(!guard.ownership_cancellation().load(Ordering::Acquire));
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn split_renewal_extends_both_deadlines() {
        let execution = Instant::now() + Duration::from_secs(2);
        let ownership = Instant::now() + Duration::from_secs(4);

        let guard = LeaseGuard::new_split(Some(execution), ownership).unwrap();

        let execution_permit = guard.permit();
        let ownership_permit = guard.ownership_permit();

        let next_execution = Instant::now() + Duration::from_secs(5);
        let next_ownership = Instant::now() + Duration::from_secs(8);

        guard
            .renew_split(Some(next_execution), next_ownership)
            .unwrap();

        assert_eq!(execution_permit.deadline(), Some(next_execution));

        assert_eq!(ownership_permit.deadline(), Some(next_ownership));
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn revoked_execution_cannot_be_restored_by_renewal() {
        let execution = Instant::now() + Duration::from_secs(3);
        let ownership = Instant::now() + Duration::from_secs(5);

        let guard = LeaseGuard::new_split(Some(execution), ownership).unwrap();

        let execution_permit = guard.permit();
        let ownership_permit = guard.ownership_permit();

        guard.stop();

        let next_ownership = Instant::now() + Duration::from_secs(8);

        assert!(
            guard
                .renew_split(
                    Some(Instant::now() + Duration::from_secs(6)),
                    next_ownership,
                )
                .is_err()
        );

        guard.renew_split(None, next_ownership).unwrap();

        assert_eq!(execution_permit.deadline(), None);
        assert_eq!(ownership_permit.deadline(), Some(next_ownership));

        assert!(guard.stopped());
        assert!(!guard.ownership_lost());
    }

    #[test]
    fn split_guard_rejects_legacy_renewal() {
        let execution = Instant::now() + Duration::from_secs(2);
        let ownership = Instant::now() + Duration::from_secs(4);

        let guard = LeaseGuard::new_split(Some(execution), ownership).unwrap();

        assert!(
            guard
                .renew(Instant::now() + Duration::from_secs(5))
                .is_err()
        );
    }

    #[test]
    fn ownership_expiry_is_irreversible() {
        let ownership = Instant::now() + Duration::from_millis(50);

        let guard = LeaseGuard::new_split(None, ownership).unwrap();

        assert!(wait_for(
            guard.ownership_cancellation(),
            Duration::from_secs(2)
        ));

        assert!(guard.ownership_lost());

        assert!(
            guard
                .renew_split(None, Instant::now() + Duration::from_secs(5))
                .is_err()
        );
    }

    #[test]
    fn ownership_dispatch_caps_operation_deadline() {
        let ownership = Instant::now() + Duration::from_secs(5);
        let guard = LeaseGuard::new_split(None, ownership).unwrap();
        let permit = guard.ownership_permit();
        let requested = ownership + Duration::from_secs(10);

        let dispatch = permit.authorize_dispatch(requested).unwrap();

        assert_eq!(dispatch.deadline(), ownership);
    }

    #[test]
    fn ownership_dispatch_is_rejected_after_revocation() {
        let ownership = Instant::now() + Duration::from_secs(5);
        let guard = LeaseGuard::new_split(None, ownership).unwrap();
        let permit = guard.ownership_permit();

        guard.lose_ownership();

        assert!(
            permit
                .authorize_dispatch(Instant::now() + Duration::from_secs(1))
                .is_none()
        );
    }

    #[test]
    fn execution_stop_does_not_revoke_ownership_dispatch() {
        let ownership = Instant::now() + Duration::from_secs(5);
        let guard = LeaseGuard::new_split(Some(Instant::now() + Duration::from_secs(2)), ownership)
            .unwrap();
        let permit = guard.ownership_permit();

        guard.stop();

        let dispatch = permit
            .authorize_dispatch(Instant::now() + Duration::from_secs(1))
            .unwrap();

        assert!(dispatch.deadline() <= ownership);
    }

    #[test]
    fn ownership_revocation_waits_for_dispatch_critical_section() {
        use std::sync::mpsc;

        let ownership = Instant::now() + Duration::from_secs(5);
        let guard = LeaseGuard::new_split(None, ownership).unwrap();
        let permit = guard.ownership_permit();
        let dispatch = permit
            .authorize_dispatch(Instant::now() + Duration::from_secs(2))
            .unwrap();

        thread::scope(|scope| {
            let (started_tx, started_rx) = mpsc::channel();
            let (finished_tx, finished_rx) = mpsc::channel();

            let guard_ref = &guard;
            let revoker = scope.spawn(move || {
                started_tx.send(()).unwrap();
                guard_ref.lose_ownership();
                finished_tx.send(()).unwrap();
            });

            let started = started_rx.recv_timeout(Duration::from_secs(1));
            let premature = finished_rx.recv_timeout(Duration::from_millis(20));

            // Release the dispatch lock before assertions: on failure, the
            // scope must still be able to join the revocation thread.
            drop(dispatch);
            started.expect("revocation thread did not start");
            assert!(matches!(premature, Err(mpsc::RecvTimeoutError::Timeout)));

            finished_rx
                .recv_timeout(Duration::from_secs(1))
                .expect("ownership revocation did not complete");
            revoker.join().unwrap();
        });

        assert!(
            permit
                .authorize_dispatch(Instant::now() + Duration::from_secs(1))
                .is_none()
        );
    }

    #[cfg(target_os = "linux")]
    #[test]
    fn computation_stop_serializes_with_gate_dispatch() {
        use std::sync::mpsc;
        let now = Instant::now();
        let guard = LeaseGuard::new_split(
            Some(now + Duration::from_secs(5)),
            now + Duration::from_secs(10),
        )
        .unwrap();
        let permit = guard.permit();
        let dispatch = permit
            .authorize_dispatch(now + Duration::from_secs(2))
            .unwrap();
        thread::scope(|scope| {
            let (started_tx, started_rx) = mpsc::channel();
            let (finished_tx, finished_rx) = mpsc::channel();
            let guard_ref = &guard;
            let revoker = scope.spawn(move || {
                started_tx.send(()).unwrap();
                guard_ref.stop();
                finished_tx.send(()).unwrap();
            });
            let started = started_rx.recv_timeout(Duration::from_secs(1));
            let premature = finished_rx.recv_timeout(Duration::from_millis(20));
            drop(dispatch);
            started.expect("stop thread did not start");
            assert!(matches!(premature, Err(mpsc::RecvTimeoutError::Timeout)));
            finished_rx.recv_timeout(Duration::from_secs(1)).unwrap();
            revoker.join().unwrap();
        });
        assert!(
            permit
                .authorize_dispatch(now + Duration::from_secs(2))
                .is_none()
        );
        assert!(
            guard
                .ownership_permit()
                .authorize_dispatch(now + Duration::from_secs(2))
                .is_some()
        );
    }

    #[test]
    fn rejects_execution_deadline_after_ownership_deadline() {
        let ownership = Instant::now() + Duration::from_secs(2);
        let execution = ownership + Duration::from_secs(1);

        assert!(LeaseGuard::new_split(Some(execution), ownership).is_err());
    }
}

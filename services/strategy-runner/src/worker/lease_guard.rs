//! Local conservative lease timer. Expiry/revocation is irreversible.
//! A native watchdog still owns actual termination and verified cleanup.
use std::{
    sync::{
        Arc, Condvar, Mutex,
        atomic::{AtomicBool, Ordering},
    },
    thread::{self, JoinHandle},
    time::Instant,
};

struct State {
    deadline: Instant,
    closed: bool,
    lost: bool,
}
struct Shared {
    state: Mutex<State>,
    wake: Condvar,
    cancelled: AtomicBool,
    stopped: AtomicBool,
    #[cfg(target_os = "linux")]
    start: Mutex<Option<super::contracts::NativeProcessObservation>>,
}

/// Read-only native release authorization, incapable of renewing a lease.
#[cfg(target_os = "linux")]
#[derive(Clone)]
pub(crate) struct LeasePermit {
    shared: Arc<Shared>,
}
#[cfg(target_os = "linux")]
impl LeasePermit {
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
        let state = self.shared.state.lock().ok()?;
        if state.closed
            || state.lost
            || self.shared.cancelled.load(Ordering::Acquire)
            || Instant::now() >= state.deadline
        {
            self.shared.cancelled.store(true, Ordering::Release);
            return None;
        }
        Some(state.deadline)
    }
}
pub struct LeaseGuard {
    shared: Arc<Shared>,
    thread: Option<JoinHandle<()>>,
}
impl LeaseGuard {
    pub fn new(deadline: Instant) -> Result<Self, String> {
        if deadline <= Instant::now() {
            return Err("lease expired".into());
        }
        let shared = Arc::new(Shared {
            state: Mutex::new(State {
                deadline,
                closed: false,
                lost: false,
            }),
            wake: Condvar::new(),
            cancelled: AtomicBool::new(false),
            stopped: AtomicBool::new(false),
            #[cfg(target_os = "linux")]
            start: Mutex::new(None),
        });
        let timer = shared.clone();
        let handle = thread::Builder::new()
            .name("qd-lease-expiry".into())
            .spawn(move || {
                let Ok(mut state) = timer.state.lock() else {
                    timer.cancelled.store(true, Ordering::Release);
                    return;
                };
                loop {
                    if state.closed || state.lost {
                        break;
                    }
                    let remaining = state.deadline.saturating_duration_since(Instant::now());
                    if remaining.is_zero() {
                        state.lost = true;
                        timer.cancelled.store(true, Ordering::Release);
                        break;
                    }
                    match timer.wake.wait_timeout(state, remaining) {
                        Ok((next, _)) => state = next,
                        Err(_) => {
                            timer.cancelled.store(true, Ordering::Release);
                            break;
                        }
                    }
                }
            })
            .map_err(|_| "lease timer startup failed")?;
        Ok(Self {
            shared,
            thread: Some(handle),
        })
    }
    #[cfg(target_os = "linux")]
    pub(crate) fn permit(&self) -> LeasePermit {
        LeasePermit {
            shared: self.shared.clone(),
        }
    }
    #[cfg(target_os = "linux")]
    pub(crate) fn start_observation(&self) -> Option<super::contracts::NativeProcessObservation> {
        self.shared.start.lock().ok()?.clone()
    }
    pub fn cancellation(&self) -> &AtomicBool {
        &self.shared.cancelled
    }
    pub fn stopped(&self) -> bool {
        self.shared.stopped.load(Ordering::Acquire)
    }
    pub fn lost(&self) -> bool {
        match self.shared.state.lock() {
            Ok(s) => s.lost || Instant::now() >= s.deadline,
            Err(_) => true,
        }
    }
    pub fn renew(&self, deadline: Instant) -> Result<(), String> {
        let mut s = self
            .shared
            .state
            .lock()
            .map_err(|_| "lease state poisoned")?;
        let now = Instant::now();
        if s.closed || s.lost || now >= s.deadline || now >= deadline {
            s.lost = true;
            self.shared.cancelled.store(true, Ordering::Release);
            self.shared.wake.notify_all();
            return Err("expired lease cannot revive".into());
        }
        s.deadline = deadline;
        self.shared.wake.notify_all();
        Ok(())
    }
    pub fn stop(&self) {
        self.shared.stopped.store(true, Ordering::Release);
        self.shared.cancelled.store(true, Ordering::Release);
    }
    pub fn lose(&self) {
        self.shared.cancelled.store(true, Ordering::Release);
        if let Ok(mut s) = self.shared.state.lock() {
            s.lost = true;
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
    #[test]
    fn expiry_is_independent_and_cannot_revive() {
        let guard = LeaseGuard::new(Instant::now() + Duration::from_millis(40)).unwrap();
        let end = Instant::now() + Duration::from_secs(2);
        while !guard.cancellation().load(Ordering::Acquire) && Instant::now() < end {
            thread::sleep(Duration::from_millis(5));
        }
        assert!(guard.lost());
        assert!(guard.cancellation().load(Ordering::Acquire));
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
}

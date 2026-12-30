//! E6.4b — Pure recovery policy. Labels are identity evidence, not authority.
//! Only the trusted coordinator can supply abandonment and exclusivity evidence.

use std::time::Instant;

use super::sandbox_lifecycle::AttemptIdentity;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ProcessState {
    Absent,
    Created,
    Running,
    Exited,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum ParentState {
    Absent,
    Empty,
    Populated,
    Frozen,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct InventoryState {
    pub execution: ProcessState,
    pub stage: ProcessState,
    pub verify: ProcessState,
    pub parent: ParentState,
    pub source_present: bool,
}

/// A caller assertion, NOT a lease, signature or authorization service.
/// The trusted coordinator must first fence out every former owner, settle
/// pending daemon mutations and prevent starts, execs and external migrations.
/// It must hold that exclusivity until recovery returns, even on error.
#[derive(Debug)]
pub struct RecoveryGrant {
    attempt: AttemptIdentity,
    engine_id: String,
    expires_at: Instant,
    dispose_source: bool,
}

impl RecoveryGrant {
    pub fn new(
        attempt: AttemptIdentity,
        engine_id: String,
        expires_at: Instant,
        dispose_source: bool,
    ) -> Self {
        Self {
            attempt,
            engine_id,
            expires_at,
            dispose_source,
        }
    }

    pub fn permits(&self, attempt: &AttemptIdentity, engine_id: &str, now: Instant) -> bool {
        &self.attempt == attempt && self.engine_id == engine_id && now < self.expires_at
    }

    pub fn expires_at(&self) -> Instant {
        self.expires_at
    }
    pub fn dispose_source(&self) -> bool {
        self.dispose_source
    }
}

#[derive(Debug)]
pub enum RecoveryAuthority {
    Active,
    Unavailable,
    Abandoned(RecoveryGrant),
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum RecoveryDecision {
    LeaveActive,
    Defer,
    RejectAuthority,
    Quarantine,
    Recover,
    AlreadyReconciled,
}

/// This decision is advisory. Every mutation still needs freshly verified
/// resource identities and an unexpired grant at the point of use.
pub fn decide(
    inventory: InventoryState,
    authority: &RecoveryAuthority,
    attempt: &AttemptIdentity,
    engine_id: &str,
    now: Instant,
) -> RecoveryDecision {
    use ProcessState::{Absent, Running};
    let grant = match authority {
        RecoveryAuthority::Active => return RecoveryDecision::LeaveActive,
        RecoveryAuthority::Unavailable => return RecoveryDecision::Defer,
        RecoveryAuthority::Abandoned(grant) => grant,
    };
    if !grant.permits(attempt, engine_id, now) {
        return RecoveryDecision::RejectAuthority;
    }
    let any_container =
        inventory.execution != Absent || inventory.stage != Absent || inventory.verify != Absent;
    let helpers_present = inventory.stage != Absent || inventory.verify != Absent;
    if inventory.parent == ParentState::Frozen
        || (any_container && !inventory.source_present)
        || (inventory.execution == Running && inventory.parent == ParentState::Absent)
        || (inventory.execution != Absent && helpers_present)
        || (inventory.stage != Absent && inventory.verify != Absent)
        || (helpers_present && inventory.parent == ParentState::Populated)
    {
        return RecoveryDecision::Quarantine;
    }
    if !any_container
        && inventory.parent == ParentState::Absent
        && (!inventory.source_present || !grant.dispose_source())
    {
        RecoveryDecision::AlreadyReconciled
    } else {
        RecoveryDecision::Recover
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::time::Duration;

    fn attempt(fence: u64) -> AttemptIdentity {
        AttemptIdentity::new("execution", "attempt", "worker", fence).unwrap()
    }
    fn empty() -> InventoryState {
        InventoryState {
            execution: ProcessState::Absent,
            stage: ProcessState::Absent,
            verify: ProcessState::Absent,
            parent: ParentState::Absent,
            source_present: false,
        }
    }
    fn grant(now: Instant, fence: u64, dispose: bool) -> RecoveryAuthority {
        RecoveryAuthority::Abandoned(RecoveryGrant::new(
            attempt(fence),
            "engine".to_owned(),
            now + Duration::from_secs(5),
            dispose,
        ))
    }
    #[test]
    fn active_and_unknown_never_authorize_cleanup() {
        let now = Instant::now();
        let mut state = empty();
        state.parent = ParentState::Populated;
        assert_eq!(
            decide(
                state,
                &RecoveryAuthority::Active,
                &attempt(1),
                "engine",
                now
            ),
            RecoveryDecision::LeaveActive
        );
        assert_eq!(
            decide(
                state,
                &RecoveryAuthority::Unavailable,
                &attempt(1),
                "engine",
                now
            ),
            RecoveryDecision::Defer
        );
    }
    #[test]
    fn rejects_stale_fence_wrong_engine_and_expiry() {
        let now = Instant::now();
        let authority = grant(now, 1, true);
        for (identity, engine, time) in [
            (attempt(2), "engine", now),
            (attempt(1), "other", now),
            (attempt(1), "engine", now + Duration::from_secs(5)),
        ] {
            assert_eq!(
                decide(empty(), &authority, &identity, engine, time),
                RecoveryDecision::RejectAuthority
            );
        }
    }
    #[test]
    fn contradictory_resources_are_quarantined() {
        let now = Instant::now();
        let authority = grant(now, 1, true);
        for state in [
            InventoryState {
                execution: ProcessState::Running,
                source_present: true,
                ..empty()
            },
            InventoryState {
                parent: ParentState::Frozen,
                ..empty()
            },
            InventoryState {
                stage: ProcessState::Exited,
                ..empty()
            },
            InventoryState {
                stage: ProcessState::Running,
                verify: ProcessState::Created,
                source_present: true,
                ..empty()
            },
            InventoryState {
                execution: ProcessState::Created,
                stage: ProcessState::Created,
                source_present: true,
                ..empty()
            },
        ] {
            assert_eq!(
                decide(state, &authority, &attempt(1), "engine", now),
                RecoveryDecision::Quarantine
            );
        }
    }
    #[test]
    fn recovers_owned_running_exited_or_orphan_parent() {
        let now = Instant::now();
        let authority = grant(now, 1, true);
        for state in [
            InventoryState {
                execution: ProcessState::Running,
                parent: ParentState::Populated,
                source_present: true,
                ..empty()
            },
            InventoryState {
                execution: ProcessState::Exited,
                parent: ParentState::Empty,
                source_present: true,
                ..empty()
            },
            InventoryState {
                parent: ParentState::Populated,
                ..empty()
            },
            InventoryState {
                stage: ProcessState::Running,
                source_present: true,
                ..empty()
            },
        ] {
            assert_eq!(
                decide(state, &authority, &attempt(1), "engine", now),
                RecoveryDecision::Recover
            );
        }
    }
    #[test]
    fn source_disposition_is_explicit_and_absence_is_idempotent() {
        let now = Instant::now();
        let state = InventoryState {
            source_present: true,
            ..empty()
        };
        assert_eq!(
            decide(state, &grant(now, 1, false), &attempt(1), "engine", now),
            RecoveryDecision::AlreadyReconciled
        );
        assert_eq!(
            decide(state, &grant(now, 1, true), &attempt(1), "engine", now),
            RecoveryDecision::Recover
        );
        assert_eq!(
            decide(empty(), &grant(now, 1, true), &attempt(1), "engine", now),
            RecoveryDecision::AlreadyReconciled
        );
    }
}

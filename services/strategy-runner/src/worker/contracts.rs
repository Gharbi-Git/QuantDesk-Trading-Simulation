use crate::runtime::sandbox_lifecycle::AttemptIdentity;
use crate::runtime::workspace_manifest::validate_identifier;
use serde::{Deserialize, Serialize};
use std::time::{Duration, Instant};

pub const MAX_SOURCE_HEX: usize = 16 * 1024 * 1024;
pub const MAX_MESSAGE: usize = 24 * 1024 * 1024;
pub const MAX_LEASE_MS: u64 = 120_000;

pub fn digest(value: &str) -> bool {
    value.strip_prefix("sha256:").is_some_and(|v| {
        v.len() == 64
            && v.bytes()
                .all(|b| b.is_ascii_digit() || (b'a'..=b'f').contains(&b))
    })
}

/// Local pilot-only preclaim cache observation. Paths and installation commands
/// are never provided by the coordinator; only the registered digest is selectable.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct EnvironmentInventory {
    pub worker_id: String,
    pub environment_digest: String,
    pub runtime_image_id: String,
    pub state: String,
    pub can_prepare: bool,
}

#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct EnvironmentSyncReply {
    pub request_id: String,
    pub worker_id: String,
    pub claim_allowed: bool,
    pub prepare_digest: Option<String>,
}

impl EnvironmentSyncReply {
    pub fn validate(&self, id: &str, inventory: &EnvironmentInventory) -> Result<(), String> {
        if self.request_id != id
            || self.worker_id != inventory.worker_id
            || !digest(&inventory.environment_digest)
            || !digest(&inventory.runtime_image_id)
            || !matches!(inventory.state.as_str(), "READY" | "MISSING")
            || (inventory.state == "READY" && inventory.can_prepare)
            || (self.claim_allowed && (inventory.state != "READY" || self.prepare_digest.is_some()))
            || self.prepare_digest.as_ref().is_some_and(|d| {
                d != &inventory.environment_digest
                    || inventory.state != "MISSING"
                    || !inventory.can_prepare
            })
        {
            return Err("invalid environment coordination response".into());
        }

        Ok(())
    }
}

#[derive(Debug, Clone, PartialEq, Eq, PartialOrd, Ord, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Key {
    pub execution_id: String,
    pub attempt_id: String,
    pub worker_id: String,
    pub fence_generation: u64,
}

impl Key {
    pub fn identity(&self) -> Result<AttemptIdentity, String> {
        AttemptIdentity::new(
            &self.execution_id,
            &self.attempt_id,
            &self.worker_id,
            self.fence_generation,
        )
        .map_err(|_| "invalid attempt identity".into())
    }
}

/// Local coordinator adapter input, not an alternative public execution schema.
/// The authority must map an authorized, resolved QEC job into these fields.
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Job {
    pub key: Key,
    pub researcher_id: String,
    pub revision_id: String,
    pub source_digest: String,
    pub environment_digest: String,
    pub entry_id: String,
    pub entry_path: String,
    pub mode: String,
    pub policy_version: String,
    pub resource_profile_id: String,
    pub metadata: String,
    pub archive_hex: String,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub working_directory: Option<String>,
    #[serde(default,skip_serializing_if="Option::is_none")]
    pub market_datasets:Option<Vec<crate::runtime::market_datasets::Input>>,
}

impl Job {
    pub fn validate(&self, worker: &str) -> Result<(), String> {
        self.key.identity()?;

        if self.key.worker_id != worker
            || validate_identifier(&self.researcher_id).is_err()
            || validate_identifier(&self.revision_id).is_err()
            || validate_identifier(&self.entry_id).is_err()
            || !digest(&self.source_digest)
            || !digest(&self.environment_digest)
            || self.entry_path.len() > 512
            || self.mode != "SCRIPT"
            || !matches!(self.policy_version.as_str(), crate::runtime::sandbox_specification::POLICY_VERSION | crate::runtime::sandbox_specification::NATIVE_WORKSPACE_POLICY | crate::runtime::sandbox_specification::MARKET_DATASET_POLICY)
            || self.working_directory.as_ref().is_some_and(|p| p.len() > 512)
            || self.resource_profile_id != "standard"
            || self.metadata.len() > 64 * 1024
            || self.archive_hex.is_empty()
            || self.archive_hex.len() > MAX_SOURCE_HEX
            || !self.archive_hex.len().is_multiple_of(2)
        {
            return Err("invalid or unsupported assignment".into());
        }

        let is_market=self.policy_version==crate::runtime::sandbox_specification::MARKET_DATASET_POLICY;
        match &self.market_datasets{
            Some(inputs) if is_market=>crate::runtime::market_datasets::validate_inputs(inputs,false)?,
            None if !is_market=>{},
            _=>return Err("market dataset policy mismatch".into())
        }
        Ok(())
    }

    pub fn archive(&self) -> Result<Vec<u8>, String> {
        if self.archive_hex.len() > MAX_SOURCE_HEX || !self.archive_hex.len().is_multiple_of(2) {
            return Err("archive size".into());
        }

        fn nibble(b: u8) -> Result<u8, String> {
            match b {
                b'0'..=b'9' => Ok(b - b'0'),
                b'a'..=b'f' => Ok(b - b'a' + 10),
                _ => Err("invalid archive encoding".into()),
            }
        }

        self.archive_hex
            .as_bytes()
            .as_chunks::<2>()
            .0
            .iter()
            .map(|p| Ok(nibble(p[0])? * 16 + nibble(p[1])?))
            .collect()
    }

    pub fn record(&self) -> Record {
        Record {
            key: self.key.clone(),
            researcher_id: self.researcher_id.clone(),
            revision_id: self.revision_id.clone(),
            source_digest: self.source_digest.clone(),
            environment_digest: self.environment_digest.clone(),
            entry_id: self.entry_id.clone(),
            entry_path: self.entry_path.clone(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Record {
    pub key: Key,
    pub researcher_id: String,
    pub revision_id: String,
    pub source_digest: String,
    pub environment_digest: String,
    pub entry_id: String,
    pub entry_path: String,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "SCREAMING_SNAKE_CASE")]
pub enum Directive {
    RunAllowed,
    StopOnly,
    FinalizeOnly,
}

#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct StopDirective {
    pub reason: String,
    pub requested_at: String,
    pub state_revision: u64,
}

impl StopDirective {
    pub fn valid(&self) -> bool {
        matches!(
            self.reason.as_str(),
            "USER_CANCELLED"
                | "DEADLINE_EXCEEDED"
                | "RESOURCE_LIMIT"
                | "POLICY_REVOKED"
                | "INFRASTRUCTURE_FAILURE"
        ) && (1..=9_007_199_254_740_991).contains(&self.state_revision)
            && (20..=40).contains(&self.requested_at.len())
            && self.requested_at.ends_with('Z')
            && self.requested_at.as_bytes().get(10) == Some(&b'T')
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Lease {
    pub key: Key,
    pub request_id: String,

    /// Remaining computation authorization at authority response creation.
    /// This is not a fresh TTL on receipt and does not represent resource ownership.
    pub remaining_ms: u64,

    /// Independent resource-ownership authority, measured from the same response
    /// creation instant as `remaining_ms`. Older protocol fixtures may omit it;
    /// the split-guard path must fail closed when it is absent.
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub ownership_remaining_ms: Option<u64>,

    pub directive: Directive,

    #[serde(default)]
    pub stop_directive: Option<StopDirective>,
}

impl Lease {
    fn validate_binding(&self, key: &Key, id: &str) -> Result<(), String> {
        if (self.directive == Directive::RunAllowed && self.stop_directive.is_some())
            || (self.directive == Directive::StopOnly && self.stop_directive.is_none())
            || self.stop_directive.as_ref().is_some_and(|d| !d.valid())
            || &self.key != key
            || self.request_id != id
            || self.remaining_ms == 0
            || self.remaining_ms > MAX_LEASE_MS
            || self.ownership_remaining_ms.is_some_and(|ownership| {
                ownership < self.remaining_ms
                    || ownership > MAX_LEASE_MS
                    || (self.directive == Directive::StopOnly && ownership != self.remaining_ms)
            })
        {
            return Err("lease binding or duration invalid".into());
        }

        Ok(())
    }

    /// Compute authorization for starting or continuing Python computation.
    ///
    /// STOP_ONLY and FINALIZE_ONLY can preserve ownership for bounded
    /// cleanup/finalization, but they must never authorize computation.
    pub fn computation_deadline(
        &self,
        key: &Key,
        id: &str,
        sent: Instant,
        margin: Duration,
    ) -> Result<Instant, String> {
        self.validate_binding(key, id)?;

        if self.directive != Directive::RunAllowed {
            return Err("lease does not authorize computation".into());
        }

        Self::conservative_deadline(self.remaining_ms, sent, margin)
    }

    /// Compatibility name retained for existing worker call sites.
    /// Its semantics are deliberately computation-only and fail closed
    /// for STOP_ONLY and FINALIZE_ONLY directives.
    pub fn deadline(
        &self,
        key: &Key,
        id: &str,
        sent: Instant,
        margin: Duration,
    ) -> Result<Instant, String> {
        self.computation_deadline(key, id, sent, margin)
    }

    /// Explicit resource-ownership authority, never inferred from the shorter
    /// computation grant. This may remain valid after computation is forbidden.
    pub fn ownership_deadline(
        &self,
        key: &Key,
        id: &str,
        sent: Instant,
        margin: Duration,
    ) -> Result<Instant, String> {
        self.validate_binding(key, id)?;

        let remaining = self
            .ownership_remaining_ms
            .ok_or("missing ownership grant")?;

        Self::conservative_deadline(remaining, sent, margin)
    }

    fn conservative_deadline(
        remaining: u64,
        sent: Instant,
        margin: Duration,
    ) -> Result<Instant, String> {
        let usable = Duration::from_millis(remaining)
            .checked_sub(margin)
            .ok_or("lease safety margin exhausted")?;

        let deadline = sent.checked_add(usable).ok_or("lease overflow")?;

        if deadline <= Instant::now() {
            return Err("lease expired".into());
        }

        Ok(deadline)
    }
}

/// Trusted runtime observation made after verified closure (not a Python exec timestamp).
/// The enclosing authenticated Record and journal bind this observation to the attempt.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct CleanupObservation {
    pub version: u32,
    pub method: String,
    pub unix_seconds: u64,
    pub nanoseconds: u32,
}

impl CleanupObservation {
    #[cfg(any(target_os = "linux", test))]
    pub(super) fn now(method: &str) -> Option<Self> {
        let at = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .ok()?;

        Some(Self {
            version: 1,
            method: method.into(),
            unix_seconds: at.as_secs(),
            nanoseconds: at.subsec_nanos(),
        })
    }
}

/// Host-observed proof of the original pinned process, never a researcher message.
/// Times describe observations, not the unobservable exact execve/exit instant.
#[derive(Debug, Clone, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct NativeProcessObservation {
    pub version: u32,
    pub method: String,
    pub runtime_id: String,
    pub pid: u32,
    pub unix_seconds: u64,
    pub nanoseconds: u32,
}

impl NativeProcessObservation {
    #[cfg(target_os = "linux")]
    pub(crate) fn now(method: &str, runtime_id: &str, pid: u32) -> Option<Self> {
        let at = std::time::SystemTime::now()
            .duration_since(std::time::UNIX_EPOCH)
            .ok()?;

        Some(Self {
            version: 1,
            method: method.into(),
            runtime_id: runtime_id.into(),
            pid,
            unix_seconds: at.as_secs(),
            nanoseconds: at.subsec_nanos(),
        })
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Evidence {
    pub record: Record,
    pub outcome: String,
    pub stop_reason: Option<String>,
    pub control_signal: Option<String>,

    #[serde(default)]
    pub stop_directive: Option<StopDirective>,

    pub process_exit_code: Option<i32>,
    pub oom_killed: Option<bool>,
    pub gate_released: bool,
    pub never_allocated: Option<bool>,
    pub sandbox_removed: bool,
    pub source_disposed: bool,
    pub requires_reconciliation: bool,
    pub capture_status: String,
    pub stdout: String,
    pub stderr: String,
    pub observed_bytes: u64,
    pub captured_bytes: usize,
    pub cpu_usage_usec: Option<u64>,
    pub memory_last_bytes: Option<u64>,
    pub stdout_observed_bytes: u64,
    pub stderr_observed_bytes: u64,
    pub stdout_captured_bytes: usize,
    pub stderr_captured_bytes: usize,
    pub capture_issue: Option<String>,
    pub runtime_image_id: Option<String>,

    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub cleanup_observation: Option<CleanupObservation>,

    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub process_start_observation: Option<NativeProcessObservation>,

    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub process_exit_observation: Option<NativeProcessObservation>,

    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub workspace_tar_hex: Option<String>,
}

impl Evidence {
    /// Call only on the trusted path that did not allocate any native resources.
    #[cfg(any(target_os = "linux", test))]
    pub(super) fn observe_no_allocation(mut self) -> Self {
        if self.never_allocated == Some(true)
            && !self.requires_reconciliation
            && !self.gate_released
            && !self.sandbox_removed
            && !self.source_disposed
            && self.process_exit_code.is_none()
            && self.observed_bytes == 0
        {
            self.cleanup_observation = CleanupObservation::now("NEVER_ALLOCATED");
        }

        self
    }

    pub fn unlaunched(record: Record, outcome: &str, uncertain: bool) -> Self {
        Self {
            record,
            outcome: outcome.into(),
            stop_reason: None,
            control_signal: None,
            stop_directive: None,
            process_exit_code: None,
            oom_killed: None,
            gate_released: false,
            never_allocated: if uncertain { None } else { Some(true) },
            sandbox_removed: false,
            source_disposed: false,
            requires_reconciliation: uncertain,
            capture_status: if uncertain {
                "Unavailable"
            } else {
                "NotApplicable"
            }
            .into(),
            stdout: String::new(),
            stderr: String::new(),
            observed_bytes: 0,
            captured_bytes: 0,
            cpu_usage_usec: None,
            memory_last_bytes: None,
            stdout_observed_bytes: 0,
            stderr_observed_bytes: 0,
            stdout_captured_bytes: 0,
            stderr_captured_bytes: 0,
            capture_issue: None,
            runtime_image_id: None,
            cleanup_observation: None,
            process_start_observation: None,
            process_exit_observation: None,
            workspace_tar_hex: None,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn key() -> Key {
        Key {
            execution_id: "e".into(),
            attempt_id: "a".into(),
            worker_id: "w".into(),
            fence_generation: 1,
        }
    }

    #[test]
    fn rejects_stale_lease_and_wrong_echo() {
        let lease = Lease {
            key: key(),
            request_id: "r".into(),
            remaining_ms: 1000,
            ownership_remaining_ms: None,
            directive: Directive::RunAllowed,
            stop_directive: None,
        };

        assert!(
            lease
                .deadline(&key(), "x", Instant::now(), Duration::ZERO)
                .is_err()
        );

        assert!(
            lease
                .deadline(
                    &key(),
                    "r",
                    Instant::now() - Duration::from_secs(2),
                    Duration::ZERO
                )
                .is_err()
        );

        let mut wrong = key();
        wrong.fence_generation = 2;

        assert!(
            lease
                .deadline(&wrong, "r", Instant::now(), Duration::ZERO)
                .is_err()
        );
    }

    #[test]
    fn cleanup_observation_is_optional_and_bound_to_no_allocation() {
        let record = Record {
            key: key(),
            researcher_id: "u".into(),
            revision_id: "r".into(),
            source_digest: "d".into(),
            environment_digest: "d".into(),
            entry_id: "main".into(),
            entry_path: "main.py".into(),
        };

        let legacy = Evidence::unlaunched(record.clone(), "PreparationFailed", false);

        assert!(
            serde_json::to_value(&legacy)
                .unwrap()
                .get("cleanupObservation")
                .is_none()
        );

        let verified = legacy.observe_no_allocation();
        let obs = verified.cleanup_observation.as_ref().unwrap();

        assert_eq!(obs.method, "NEVER_ALLOCATED");
        assert_eq!(obs.version, 1);
        assert!(obs.nanoseconds < 1_000_000_000);

        let roundtrip: Evidence =
            serde_json::from_slice(&serde_json::to_vec(&verified).unwrap()).unwrap();

        assert_eq!(roundtrip.cleanup_observation, verified.cleanup_observation);

        assert!(
            Evidence::unlaunched(record.clone(), "PreparationFailed", true)
                .observe_no_allocation()
                .cleanup_observation
                .is_none()
        );

        let mut contradictory = Evidence::unlaunched(record, "PreparationFailed", false);

        contradictory.gate_released = true;

        assert!(
            contradictory
                .observe_no_allocation()
                .cleanup_observation
                .is_none()
        );
    }

    #[test]
    fn short_run_grant_does_not_invalidate_explicit_ownership() {
        let sent = Instant::now();

        let mut lease = Lease {
            key: key(),
            request_id: "r".into(),
            remaining_ms: 1000,
            ownership_remaining_ms: Some(15000),
            directive: Directive::RunAllowed,
            stop_directive: None,
        };

        let margin = Duration::from_secs(2);

        assert!(
            lease
                .computation_deadline(&key(), "r", sent, margin)
                .is_err()
        );

        assert_eq!(
            lease.ownership_deadline(&key(), "r", sent, margin).unwrap(),
            sent + Duration::from_secs(13)
        );

        assert!(
            lease
                .ownership_deadline(&key(), "wrong", sent, margin)
                .is_err()
        );

        assert!(
            lease
                .ownership_deadline(&key(), "r", sent - Duration::from_secs(15), margin)
                .is_err()
        );

        lease.ownership_remaining_ms = Some(999);

        assert!(lease.ownership_deadline(&key(), "r", sent, margin).is_err());

        lease.ownership_remaining_ms = Some(MAX_LEASE_MS + 1);

        assert!(lease.ownership_deadline(&key(), "r", sent, margin).is_err());

        lease.ownership_remaining_ms = None;

        assert!(lease.ownership_deadline(&key(), "r", sent, margin).is_err());
    }

    #[test]
    fn stop_only_preserves_ownership_but_never_computation() {
        let sent = Instant::now();

        let lease = Lease {
            key: key(),
            request_id: "stop-request".into(),
            remaining_ms: 15_000,
            ownership_remaining_ms: Some(15_000),
            directive: Directive::StopOnly,
            stop_directive: Some(StopDirective {
                reason: "USER_CANCELLED".into(),
                requested_at: "2026-12-13T20:00:00Z".into(),
                state_revision: 1,
            }),
        };

        assert!(
            lease
                .computation_deadline(&key(), "stop-request", sent, Duration::ZERO)
                .is_err()
        );

        assert!(
            lease
                .deadline(&key(), "stop-request", sent, Duration::ZERO)
                .is_err()
        );

        assert_eq!(
            lease
                .ownership_deadline(&key(), "stop-request", sent, Duration::from_secs(2))
                .unwrap(),
            sent + Duration::from_secs(13)
        );
    }

    #[test]
    fn finalize_only_preserves_ownership_but_never_computation() {
        let sent = Instant::now();

        let lease = Lease {
            key: key(),
            request_id: "finalize-request".into(),
            remaining_ms: 15_000,
            ownership_remaining_ms: Some(15_000),
            directive: Directive::FinalizeOnly,
            stop_directive: None,
        };

        assert!(
            lease
                .computation_deadline(&key(), "finalize-request", sent, Duration::ZERO)
                .is_err()
        );

        assert_eq!(
            lease
                .ownership_deadline(&key(), "finalize-request", sent, Duration::from_secs(2))
                .unwrap(),
            sent + Duration::from_secs(13)
        );
    }

    #[test]
    fn legacy_lease_without_ownership_is_readable_but_split_guard_fails_closed() {
        let json = serde_json::json!({
            "key": {
                "executionId": "e",
                "attemptId": "a",
                "workerId": "w",
                "fenceGeneration": 1
            },
            "requestId": "legacy",
            "remainingMs": 1000,
            "directive": "RUN_ALLOWED",
            "stopDirective": null
        });

        let lease: Lease = serde_json::from_value(json).unwrap();

        assert!(lease.ownership_remaining_ms.is_none());

        assert!(
            lease
                .computation_deadline(&key(), "legacy", Instant::now(), Duration::ZERO)
                .is_ok()
        );

        assert!(
            lease
                .ownership_deadline(&key(), "legacy", Instant::now(), Duration::ZERO)
                .is_err()
        );
    }

    #[test]
    fn delay_does_not_extend_lease() {
        let sent = Instant::now() - Duration::from_millis(100);

        let lease = Lease {
            key: key(),
            request_id: "r".into(),
            remaining_ms: 1000,
            ownership_remaining_ms: None,
            directive: Directive::RunAllowed,
            stop_directive: None,
        };

        assert_eq!(
            lease
                .computation_deadline(&key(), "r", sent, Duration::from_millis(50))
                .unwrap(),
            sent + Duration::from_millis(950)
        );
    }
}

//! Phase 6.4F.2B.2 — Deterministic attempt cgroup planning.
//!
//! Derives cgroup parent configuration from the existing
//! fenced source volume identity.
//!
//! Planning does not create, authorize or prove ownership
//! of a kernel cgroup.

use std::error::Error;
use std::fmt;

use sha2::{Digest, Sha256};

use super::cgroup_observer::{CgroupObserverError, CgroupPath};

use super::docker_source::SourceVolumePlan;

const HASH_DOMAIN: &[u8] = b"QuantDesk/M05/attempt-cgroup/v1\0";

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CgroupDriver {
    CgroupFs,
    Systemd,
}

impl CgroupDriver {
    pub fn parse(value: &str) -> PlanResult<Self> {
        match value {
            "cgroupfs" => Ok(Self::CgroupFs),
            "systemd" => Ok(Self::Systemd),

            _ => Err(CgroupPlanError::UnsupportedDriver),
        }
    }

    pub fn as_str(self) -> &'static str {
        match self {
            Self::CgroupFs => "cgroupfs",
            Self::Systemd => "systemd",
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum CgroupPlanError {
    UnsupportedDriver,
    InvalidContainerIdentity,
    MembershipMismatch,
    Path(CgroupObserverError),
}

impl fmt::Display for CgroupPlanError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Attempt cgroup planning failed: {self:?}")
    }
}

impl Error for CgroupPlanError {}

impl From<CgroupObserverError> for CgroupPlanError {
    fn from(error: CgroupObserverError) -> Self {
        Self::Path(error)
    }
}

pub type PlanResult<T> = Result<T, CgroupPlanError>;

/// Immutable cgroup allocation plan.
///
/// The parent identity is derived from the existing
/// source volume identity, which already binds the
/// engine, execution, attempt, worker and fence.
///
/// This structure is not an allocation receipt.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AttemptCgroupPlan {
    source_volume: String,
    driver: CgroupDriver,
    attempt_digest: String,
    docker_parent: String,
    kernel_parent: CgroupPath,
}

impl AttemptCgroupPlan {
    pub fn new(source: &SourceVolumePlan, driver: CgroupDriver) -> PlanResult<Self> {
        Self::derive(source.name(), driver)
    }

    fn derive(source_volume: &str, driver: CgroupDriver) -> PlanResult<Self> {
        let mut hasher = Sha256::new();

        hasher.update(HASH_DOMAIN);
        hasher.update(source_volume.as_bytes());

        let attempt_digest = format!("{:x}", hasher.finalize());

        let (docker_parent, kernel_parent) = match driver {
            CgroupDriver::CgroupFs => {
                let parent = format!("/quantdesk/m05/{attempt_digest}");

                (parent.clone(), parent)
            }

            CgroupDriver::Systemd => {
                let slice = format!("quantdesk-m05-{attempt_digest}.slice");

                let path = format!("/quantdesk.slice/quantdesk-m05.slice/{slice}");

                (slice, path)
            }
        };

        Ok(Self {
            source_volume: source_volume.to_owned(),
            driver,
            attempt_digest,
            docker_parent,
            kernel_parent: CgroupPath::new(&kernel_parent)?,
        })
    }

    pub fn source_volume(&self) -> &str {
        &self.source_volume
    }

    pub fn driver(&self) -> CgroupDriver {
        self.driver
    }

    pub fn attempt_digest(&self) -> &str {
        &self.attempt_digest
    }

    pub fn docker_parent(&self) -> &str {
        &self.docker_parent
    }

    pub fn kernel_parent(&self) -> &CgroupPath {
        &self.kernel_parent
    }

    pub fn matches_source(&self, source: &SourceVolumePlan) -> bool {
        self.source_volume == source.name()
    }

    /// Expected direct child layout for the supported
    /// Docker/runc driver convention.
    ///
    /// Must be checked against the actual host before
    /// accepting it as runtime evidence.
    pub fn expected_container_path(&self, container_id: &str) -> PlanResult<CgroupPath> {
        if !valid_container_id(container_id) {
            return Err(CgroupPlanError::InvalidContainerIdentity);
        }

        let child = match self.driver {
            CgroupDriver::CgroupFs => container_id.to_owned(),

            CgroupDriver::Systemd => {
                format!("docker-{container_id}.scope")
            }
        };

        let path = format!("{}/{}", self.kernel_parent.as_str(), child,);

        Ok(CgroupPath::new(&path)?)
    }

    /// Validates a path against this plan.
    ///
    /// This is a configuration check only. The caller
    /// must independently establish the origin of the
    /// observed membership and its process identity.
    pub fn verify_membership_path(
        &self,
        container_id: &str,
        observed_path: &CgroupPath,
    ) -> PlanResult<()> {
        let expected = self.expected_container_path(container_id)?;

        if &expected != observed_path {
            return Err(CgroupPlanError::MembershipMismatch);
        }

        Ok(())
    }
}

fn valid_container_id(value: &str) -> bool {
    value.len() == 64
        && value
            .bytes()
            .all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte))
}

#[cfg(test)]
mod tests {
    use super::*;

    const SOURCE_A: &str = "quantdesk-reference-source-a";

    const SOURCE_B: &str = "quantdesk-reference-source-b";

    fn plan(driver: CgroupDriver) -> AttemptCgroupPlan {
        AttemptCgroupPlan::derive(SOURCE_A, driver).unwrap()
    }

    #[test]
    fn accepts_only_supported_drivers() {
        assert_eq!(CgroupDriver::parse("cgroupfs"), Ok(CgroupDriver::CgroupFs),);

        assert_eq!(CgroupDriver::parse("systemd"), Ok(CgroupDriver::Systemd),);

        for value in ["", "Systemd", "systemd ", "none", "unknown"] {
            assert_eq!(
                CgroupDriver::parse(value),
                Err(CgroupPlanError::UnsupportedDriver),
            );
        }
    }

    #[test]
    fn produces_stable_attempt_identity() {
        let first = plan(CgroupDriver::CgroupFs);
        let second = plan(CgroupDriver::CgroupFs);

        assert_eq!(first, second);
        assert_eq!(first.attempt_digest().len(), 64);
        assert_eq!(first.source_volume(), SOURCE_A);
    }

    #[test]
    fn isolates_distinct_source_volume_identities() {
        let first = plan(CgroupDriver::CgroupFs);

        let second = AttemptCgroupPlan::derive(SOURCE_B, CgroupDriver::CgroupFs).unwrap();

        assert_ne!(first.attempt_digest(), second.attempt_digest(),);

        assert_ne!(first.kernel_parent(), second.kernel_parent(),);
    }

    #[test]
    fn derives_exact_cgroupfs_layout() {
        let plan = plan(CgroupDriver::CgroupFs);

        let expected = format!("/quantdesk/m05/{}", plan.attempt_digest(),);

        assert_eq!(plan.docker_parent(), expected.as_str(),);

        assert_eq!(plan.kernel_parent().as_str(), expected.as_str(),);

        let container_id = "a".repeat(64);

        let child = plan.expected_container_path(&container_id).unwrap();

        assert_eq!(child.as_str(), format!("{expected}/{container_id}"),);
    }

    #[test]
    fn derives_exact_systemd_slice_layout() {
        let plan = plan(CgroupDriver::Systemd);

        let slice = format!("quantdesk-m05-{}.slice", plan.attempt_digest(),);

        assert_eq!(plan.docker_parent(), slice.as_str(),);

        let parent = format!("/quantdesk.slice/quantdesk-m05.slice/{slice}");

        assert_eq!(plan.kernel_parent().as_str(), parent.as_str(),);

        let container_id = "b".repeat(64);

        let child = plan.expected_container_path(&container_id).unwrap();

        assert_eq!(
            child.as_str(),
            format!("{parent}/docker-{container_id}.scope"),
        );
    }

    #[test]
    fn rejects_invalid_container_identities() {
        let plan = plan(CgroupDriver::CgroupFs);

        for value in [
            String::new(),
            "a".repeat(12),
            "a".repeat(63),
            "a".repeat(65),
            "A".repeat(64),
            "g".repeat(64),
            "../container".to_owned(),
        ] {
            assert_eq!(
                plan.expected_container_path(&value),
                Err(CgroupPlanError::InvalidContainerIdentity),
            );
        }
    }

    #[test]
    fn rejects_membership_substitution() {
        for driver in [CgroupDriver::CgroupFs, CgroupDriver::Systemd] {
            let first = plan(driver);

            let second = AttemptCgroupPlan::derive(SOURCE_B, driver).unwrap();

            let container_id = "c".repeat(64);
            let other_id = "d".repeat(64);

            let expected = first.expected_container_path(&container_id).unwrap();

            assert_eq!(
                first.verify_membership_path(&container_id, &expected,),
                Ok(()),
            );

            let wrong_attempt = second.expected_container_path(&container_id).unwrap();

            let wrong_container = first.expected_container_path(&other_id).unwrap();

            let unrelated = CgroupPath::new("/unrelated").unwrap();

            for incorrect in [
                wrong_attempt,
                wrong_container,
                first.kernel_parent().clone(),
                unrelated,
            ] {
                assert_eq!(
                    first.verify_membership_path(&container_id, &incorrect,),
                    Err(CgroupPlanError::MembershipMismatch),
                );
            }
        }
    }
}

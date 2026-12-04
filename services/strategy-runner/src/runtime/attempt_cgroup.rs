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
    InvalidMembershipDocument,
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

    // ---------------------------------------------------------------------
    // Phase 6.4F.2B.3 — Unified process membership
    // ---------------------------------------------------------------------

    pub const MAX_MEMBERSHIP_BYTES: usize = 4096;

    /// Parses the unified cgroup v2 membership document.
    ///
    /// Expected format:
    /// 0::/authorized/cgroup/path\n
    ///
    /// Does not establish the process identity or origin
    /// of the supplied document.
    pub fn parse_unified_membership(bytes: &[u8]) -> PlanResult<CgroupPath> {
        if bytes.is_empty() || bytes.len() > MAX_MEMBERSHIP_BYTES {
            return Err(CgroupPlanError::InvalidMembershipDocument);
        }

        let document =
            std::str::from_utf8(bytes).map_err(|_| CgroupPlanError::InvalidMembershipDocument)?;

        let record = document
            .strip_suffix('\n')
            .ok_or(CgroupPlanError::InvalidMembershipDocument)?;

        let path = record
            .strip_prefix("0::")
            .ok_or(CgroupPlanError::InvalidMembershipDocument)?;

        if path.contains('\n') || path.contains('\r') {
            return Err(CgroupPlanError::InvalidMembershipDocument);
        }

        Ok(CgroupPath::new(path)?)
    }

    #[cfg(test)]
    mod membership_tests {
        use super::*;

        #[test]
        fn accepts_unified_membership_document() {
            let path = parse_unified_membership(b"0::/quantdesk/m05/attempt/container\n").unwrap();

            assert_eq!(path.as_str(), "/quantdesk/m05/attempt/container",);
        }

        #[test]
        fn rejects_ambiguous_membership_documents() {
            for document in [
                "",
                "0::",
                "0::/docker",
                "0::/docker\r\n",
                "1:memory:/docker\n",
                "0::/docker\n0::/other\n",
                "0::/docker\n1:memory:/other\n",
                "0::/docker/../other\n",
                "0::/docker//other\n",
                "0::/\n",
                "0::/docker\n\n",
            ] {
                assert!(
                    parse_unified_membership(document.as_bytes()).is_err(),
                    "Accepted invalid membership: {document:?}",
                );
            }

            assert!(parse_unified_membership(&[0xff, b'\n']).is_err());
        }

        #[test]
        fn rejects_oversized_membership_document() {
            let document = vec![b'x'; MAX_MEMBERSHIP_BYTES + 1];

            assert_eq!(
                parse_unified_membership(&document),
                Err(CgroupPlanError::InvalidMembershipDocument),
            );
        }
    }

    // ---------------------------------------------------------------------
    // Trusted Linux acceptance — actual Docker cgroup membership
    // ---------------------------------------------------------------------

    #[cfg(all(test, target_os = "linux"))]
    mod live_binding_tests {
        use super::*;

        use std::fs::File;
        use std::io::Read;

        use crate::runtime::cgroup_observer::CgroupObserver;

        fn required_environment(name: &str) -> String {
            std::env::var(name).unwrap_or_else(|_| panic!("Missing test configuration: {name}"))
        }

        fn read_process_membership(pid: u32) -> CgroupPath {
            assert!(pid > 0);
            assert!(pid <= i32::MAX as u32);

            let path = format!("/proc/{pid}/cgroup");

            let file = File::open(path).expect("Cannot open target process membership");

            let mut bytes = Vec::with_capacity(256);

            file.take((MAX_MEMBERSHIP_BYTES + 1) as u64)
                .read_to_end(&mut bytes)
                .expect("Cannot read target process membership");

            parse_unified_membership(&bytes).expect("Invalid unified membership document")
        }

        #[test]
        #[ignore = "requires live Docker attempt and host namespaces"]
        fn observes_attempt_population_transition() {
            use std::thread;
            use std::time::{Duration, Instant};

            let driver =
                CgroupDriver::parse(&required_environment("QUANTDESK_TEST_CGROUP_DRIVER")).unwrap();

            let source_token = required_environment("QUANTDESK_TEST_SOURCE_TOKEN");

            let container_id = required_environment("QUANTDESK_TEST_CONTAINER_ID");

            let pid = required_environment("QUANTDESK_TEST_CONTAINER_PID")
                .parse::<u32>()
                .expect("Invalid target PID");

            let plan = AttemptCgroupPlan::derive(&source_token, driver).unwrap();

            // Independently establish initial membership.
            let membership = read_process_membership(pid);

            plan.verify_membership_path(&container_id, &membership)
                .expect("Initial process membership mismatch");

            // Pin the attempt parent before the process exits.
            let parent = CgroupObserver::open(plan.kernel_parent().clone())
                .expect("Cannot pin attempt parent cgroup");

            let child = CgroupObserver::open(plan.expected_container_path(&container_id).unwrap())
                .expect("Cannot open container cgroup");

            let initial_parent = parent.observe().expect("Cannot observe initial parent");

            let initial_child = child.observe().expect("Cannot observe initial child");

            assert!(
                initial_parent.populated(),
                "Attempt parent must initially be populated"
            );

            assert!(
                initial_child.populated(),
                "Container must initially be populated"
            );

            assert!(
                !initial_parent.frozen() && !initial_child.frozen(),
                "Initial hierarchy must not be frozen"
            );

            assert_eq!(
                read_process_membership(pid),
                membership,
                "Initial membership changed"
            );

            println!("PASS initial container membership");
            println!("PASS attempt parent pinned");
            println!("INITIAL_POPULATED=1");

            // Docker may remove its child cgroup when the
            // container exits. We retain the parent observer.
            drop(child);

            let started = Instant::now();

            let deadline = started + Duration::from_secs(60);

            let interval = Duration::from_millis(100);

            loop {
                assert!(
                    Instant::now() < deadline,
                    "Timed out waiting for empty hierarchy"
                );

                // A missing or replaced parent is a failure,
                // never evidence of an empty hierarchy.
                let events = parent
                    .observe()
                    .expect("Attempt parent disappeared or changed");

                assert!(Instant::now() < deadline, "Observation deadline exceeded");

                assert!(!events.frozen(), "Unexpected frozen attempt hierarchy");

                if !events.populated() {
                    break;
                }

                let remaining = deadline.saturating_duration_since(Instant::now());

                thread::sleep(interval.min(remaining));
            }

            // Confirm the same pinned directory remains
            // observable and empty.
            thread::sleep(interval);

            let final_events = parent
                .observe()
                .expect("Parent lost after population transition");

            assert!(
                Instant::now() < deadline,
                "Final observation deadline exceeded"
            );

            assert!(
                !final_events.populated(),
                "Attempt hierarchy became populated again"
            );

            assert!(
                !final_events.frozen(),
                "Final hierarchy unexpectedly frozen"
            );

            println!("FINAL_POPULATED=0");

            println!("PASS same parent directory retained");

            println!("PASS recursive population transition");

            println!("KERNEL_PARENT={}", parent.path().as_str(),);

            println!("OBSERVATION_DURATION_MS={}", started.elapsed().as_millis(),);

            println!("M05_CGROUP_POPULATION_TRANSITION_OK");
        }

        #[test]
        #[ignore = "requires trusted host PID and cgroup namespaces"]
        fn observes_live_attempt_binding() {
            let driver =
                CgroupDriver::parse(&required_environment("QUANTDESK_TEST_CGROUP_DRIVER")).unwrap();

            let source_token = required_environment("QUANTDESK_TEST_SOURCE_TOKEN");

            let container_id = required_environment("QUANTDESK_TEST_CONTAINER_ID");

            let pid = required_environment("QUANTDESK_TEST_CONTAINER_PID")
                .parse::<u32>()
                .expect("Invalid target PID");

            // Test-only derivation. Production planning
            // must use the validated SourceVolumePlan.
            let plan = AttemptCgroupPlan::derive(&source_token, driver).unwrap();

            let expected_child = plan.expected_container_path(&container_id).unwrap();

            let first_membership = read_process_membership(pid);

            plan.verify_membership_path(&container_id, &first_membership)
                .expect("Process is outside the expected hierarchy");

            println!("PASS actual kernel process membership");

            let parent = CgroupObserver::open(plan.kernel_parent().clone())
                .expect("Cannot open planned parent cgroup");

            let child =
                CgroupObserver::open(expected_child).expect("Cannot open planned container cgroup");

            let parent_events = parent.observe().expect("Cannot observe parent cgroup");

            let child_events = child.observe().expect("Cannot observe container cgroup");

            assert!(
                parent_events.populated(),
                "Parent hierarchy must be populated"
            );

            assert!(
                child_events.populated(),
                "Container hierarchy must be populated"
            );

            assert!(
                !parent_events.frozen() && !child_events.frozen(),
                "Test hierarchy must not be frozen"
            );

            let second_membership = read_process_membership(pid);

            assert_eq!(
                first_membership, second_membership,
                "Process membership changed during observation"
            );

            println!("PASS deterministic parent identity");

            println!("PASS exact container child identity");

            println!("PASS recursive parent population");

            println!("PASS stable process membership");

            println!("CGROUP_DRIVER={}", driver.as_str(),);

            println!("KERNEL_PARENT={}", plan.kernel_parent().as_str(),);

            println!("KERNEL_CONTAINER={}", second_membership.as_str(),);

            println!("M05_LIVE_CGROUP_BINDING_OK");
        }
    }
}

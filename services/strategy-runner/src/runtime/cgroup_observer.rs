//! Phase 6.4F.2B — Native Linux cgroup observation
//! and trusted attempt parent provisioning.
//!
//! E6.1 — Native cgroup resource accounting.
//!
//! Uses safe Rust syscall wrappers.
//!
//! Observation establishes the state of a cgroup directory,
//! not its authorization or binding to a Docker attempt.
//!
//! Parent provisioning requires an administrator-managed
//! hierarchy and exclusive trusted infrastructure control.
//!
//! Lifecycle integration remains separate.

use std::error::Error;
use std::fmt;

use super::cgroup_events::CgroupEventsError;
use super::cgroup_resources::CgroupResourceError;

const MAX_PATH_BYTES: usize = 1024;
const MAX_COMPONENTS: usize = 16;
const MAX_COMPONENT_BYTES: usize = 255;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CgroupObserverError {
    InvalidPath,
    OpenFailed(std::io::ErrorKind),
    MetadataFailed,
    WrongFilesystem,
    WrongObjectType,
    IdentityChanged,
    Events(CgroupEventsError),
    Resources(CgroupResourceError),
}

impl fmt::Display for CgroupObserverError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Cgroup observation failed: {self:?}")
    }
}

impl Error for CgroupObserverError {}

impl From<CgroupEventsError> for CgroupObserverError {
    fn from(error: CgroupEventsError) -> Self {
        Self::Events(error)
    }
}

impl From<CgroupResourceError> for CgroupObserverError {
    fn from(error: CgroupResourceError) -> Self {
        Self::Resources(error)
    }
}

pub type ObserverResult<T> = Result<T, CgroupObserverError>;

/// Canonical path relative to the cgroup v2 hierarchy.
///
/// Construction does not establish authorization.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct CgroupPath {
    value: String,
}

impl CgroupPath {
    pub fn new(value: &str) -> ObserverResult<Self> {
        if value.len() > MAX_PATH_BYTES {
            return Err(CgroupObserverError::InvalidPath);
        }

        let relative = value
            .strip_prefix('/')
            .ok_or(CgroupObserverError::InvalidPath)?;

        let components: Vec<&str> = relative.split('/').collect();

        if components.len() > MAX_COMPONENTS
            || !components
                .iter()
                .all(|component| valid_component(component))
        {
            return Err(CgroupObserverError::InvalidPath);
        }

        Ok(Self {
            value: value.to_owned(),
        })
    }

    pub fn as_str(&self) -> &str {
        &self.value
    }
}

fn valid_component(value: &str) -> bool {
    !value.is_empty()
        && value.len() <= MAX_COMPONENT_BYTES
        && value != "."
        && value != ".."
        && value.bytes().all(|byte| {
            byte.is_ascii_alphanumeric() || matches!(byte, b'.' | b'_' | b'-' | b':' | b'@')
        })
}

#[cfg(target_os = "linux")]
pub use native::{AttemptParent, CgroupObserver, ParentError, ParentResult};

#[cfg(target_os = "linux")]
mod native {
    use std::fs::File;
    use std::os::unix::fs::MetadataExt;
    use std::time::Instant;

    use rustix::fs::{AtFlags, Mode, OFlags, fstatfs, mkdirat, open, openat, unlinkat};

    use rustix::io::Errno;

    use super::*;

    use crate::runtime::attempt_cgroup::{AttemptCgroupPlan, CgroupDriver};

    use crate::runtime::cgroup_events::{CgroupEvents, read_cgroup_events};

    use crate::runtime::cgroup_resources::{
        ResourceCounters, ResourceSnapshot, parse_cpu_stat, parse_current_value,
        parse_memory_events, parse_pids_events, read_resource_document,
    };

    const CGROUP_ROOT: &str = "/sys/fs/cgroup";

    const ATTEMPT_ROOT: &str = "/quantdesk/m05";

    // -------------------------------------------------
    // Native directory identity
    // -------------------------------------------------

    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    struct DirectoryIdentity {
        device: u64,
        inode: u64,
    }

    // -------------------------------------------------
    // Native read-only cgroup observation
    // -------------------------------------------------

    /// Pinned, read-only cgroup directory.
    ///
    /// Must be opened by trusted worker code.
    /// Never accept a researcher-supplied path.
    #[derive(Debug)]
    pub struct CgroupObserver {
        path: CgroupPath,
        directory: File,
        identity: DirectoryIdentity,
    }

    impl CgroupObserver {
        pub fn open(path: CgroupPath) -> ObserverResult<Self> {
            let directory = open_group(&path)?;

            let identity = directory_identity(&directory)?;

            Ok(Self {
                path,
                directory,
                identity,
            })
        }

        pub fn path(&self) -> &CgroupPath {
            &self.path
        }

        /// Read fresh kernel evidence.
        ///
        /// Validate the pinned directory and its current
        /// path before and after reading.
        pub fn observe(&self) -> ObserverResult<CgroupEvents> {
            self.ensure_current_directory()?;

            let events_file = open_child(&self.directory, "cgroup.events", false)?;

            ensure_cgroup2(&events_file)?;

            let metadata = events_file
                .metadata()
                .map_err(|_| CgroupObserverError::MetadataFailed)?;

            if !metadata.is_file() {
                return Err(CgroupObserverError::WrongObjectType);
            }

            if metadata.dev() != self.identity.device {
                return Err(CgroupObserverError::IdentityChanged);
            }

            let observation = read_cgroup_events(events_file)?;

            self.ensure_current_directory()?;

            Ok(observation)
        }

        // -------------------------------------------------
        // E6.1 — Native resource accounting
        // -------------------------------------------------

        /// Reads native resource accounting from the
        /// original pinned cgroup directory.
        ///
        /// Every required controller document must be
        /// available and valid. Missing files are errors,
        /// not implicit zero-valued counters.
        ///
        /// This operation never enables controllers,
        /// modifies limits or changes cgroup membership.
        ///
        /// The observations are sequential, not atomic.
        ///
        /// The caller must establish that this observer
        /// is bound to the authorized execution cgroup.
        pub fn observe_resources(&self) -> ObserverResult<ResourceSnapshot> {
            let observed_from = Instant::now();

            self.ensure_current_directory()?;

            let cpu = parse_cpu_stat(&self.read_resource_file("cpu.stat")?)?;

            let memory_current_bytes =
                parse_current_value(&self.read_resource_file("memory.current")?)?;

            let memory_events = parse_memory_events(&self.read_resource_file("memory.events")?)?;

            let pids_current = parse_current_value(&self.read_resource_file("pids.current")?)?;

            let pids_events = parse_pids_events(&self.read_resource_file("pids.events")?)?;

            // Re-establish the original directory
            // identity after the complete observation.
            self.ensure_current_directory()?;

            let observed_until = Instant::now();

            Ok(ResourceSnapshot {
                observed_from,
                observed_until,

                counters: ResourceCounters {
                    cpu,
                    memory_current_bytes,
                    memory_events,
                    pids_current,
                    pids_events,
                },
            })
        }

        /// Reads one fixed resource document relative
        /// to the original pinned directory descriptor.
        ///
        /// Only allowlisted kernel resource filenames
        /// are accepted.
        ///
        /// The read is bounded by document size.
        /// This does not establish an I/O deadline.
        fn read_resource_file(&self, name: &'static str) -> ObserverResult<Vec<u8>> {
            if !matches!(
                name,
                "cpu.stat" | "memory.current" | "memory.events" | "pids.current" | "pids.events"
            ) {
                return Err(CgroupObserverError::InvalidPath);
            }

            self.ensure_current_directory()?;

            let file = open_child(&self.directory, name, false)?;

            ensure_cgroup2(&file)?;

            let metadata = file
                .metadata()
                .map_err(|_| CgroupObserverError::MetadataFailed)?;

            if !metadata.is_file() {
                return Err(CgroupObserverError::WrongObjectType);
            }

            if metadata.dev() != self.identity.device {
                return Err(CgroupObserverError::IdentityChanged);
            }

            let bytes = read_resource_document(file)?;

            self.ensure_current_directory()?;

            Ok(bytes)
        }

        fn ensure_current_directory(&self) -> ObserverResult<()> {
            let pinned = directory_identity(&self.directory)?;

            let reopened = open_group(&self.path)?;

            let current = directory_identity(&reopened)?;

            if pinned != self.identity || current != self.identity {
                return Err(CgroupObserverError::IdentityChanged);
            }

            Ok(())
        }
    }

    // -------------------------------------------------
    // Safe descriptor-based filesystem operations
    // -------------------------------------------------

    fn open_group(path: &CgroupPath) -> ObserverResult<File> {
        let root_fd = open(
            CGROUP_ROOT,
            OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
            Mode::empty(),
        )
        .map_err(map_open_error)?;

        let mut directory = File::from(root_fd);

        ensure_cgroup2(&directory)?;

        let root_identity = directory_identity(&directory)?;

        for component in path.as_str().trim_start_matches('/').split('/') {
            let child = open_child(&directory, component, true)?;

            ensure_cgroup2(&child)?;

            let identity = directory_identity(&child)?;

            if identity.device != root_identity.device {
                return Err(CgroupObserverError::WrongFilesystem);
            }

            directory = child;
        }

        Ok(directory)
    }

    fn open_child(parent: &File, name: &str, directory_only: bool) -> ObserverResult<File> {
        if !valid_component(name) {
            return Err(CgroupObserverError::InvalidPath);
        }

        let mut flags = OFlags::RDONLY | OFlags::CLOEXEC | OFlags::NOFOLLOW | OFlags::NONBLOCK;

        if directory_only {
            flags |= OFlags::DIRECTORY;
        }

        let descriptor = openat(parent, name, flags, Mode::empty()).map_err(map_open_error)?;

        Ok(File::from(descriptor))
    }

    fn map_open_error(error: Errno) -> CgroupObserverError {
        let error = std::io::Error::from_raw_os_error(error.raw_os_error());

        CgroupObserverError::OpenFailed(error.kind())
    }

    fn ensure_cgroup2(file: &File) -> ObserverResult<()> {
        let information = fstatfs(file).map_err(|_| CgroupObserverError::MetadataFailed)?;

        // Linux CGROUP2_SUPER_MAGIC.
        if information.f_type != 0x6367_7270 {
            return Err(CgroupObserverError::WrongFilesystem);
        }

        Ok(())
    }

    fn directory_identity(directory: &File) -> ObserverResult<DirectoryIdentity> {
        let metadata = directory
            .metadata()
            .map_err(|_| CgroupObserverError::MetadataFailed)?;

        if !metadata.is_dir() {
            return Err(CgroupObserverError::WrongObjectType);
        }

        if metadata.nlink() == 0 {
            return Err(CgroupObserverError::IdentityChanged);
        }

        Ok(DirectoryIdentity {
            device: metadata.dev(),
            inode: metadata.ino(),
        })
    }

    // -------------------------------------------------
    // Phase 6.4F.2B.5 — Parent provisioning errors
    // -------------------------------------------------

    #[derive(Debug)]
    pub enum ParentError {
        UnsupportedDriver,
        InvalidParentPlan,
        UnexpectedOwnership,
        UnexpectedPermissions,
        AlreadyExists,
        Populated,
        Frozen,
        OperationClosed,

        Observation(CgroupObserverError),

        MutationFailed(std::io::ErrorKind),

        AllocationUncertain(Box<ParentError>),

        RemovalUncertain(Box<ParentError>),
    }

    impl fmt::Display for ParentError {
        fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
            write!(formatter, "Attempt parent operation failed: {self:?}")
        }
    }

    impl Error for ParentError {}

    impl From<CgroupObserverError> for ParentError {
        fn from(error: CgroupObserverError) -> Self {
            Self::Observation(error)
        }
    }

    pub type ParentResult<T> = Result<T, ParentError>;

    // -------------------------------------------------
    // Trusted attempt parent provisioning
    // -------------------------------------------------

    /// Exclusively allocated parent cgroup.
    ///
    /// Preconditions:
    ///
    /// - The worker operates in a trusted host namespace.
    /// - The administrator has provisioned ATTEMPT_ROOT.
    /// - The configured owner is trusted infrastructure.
    /// - The worker exclusively controls allocation.
    /// - Researcher processes cannot modify this hierarchy.
    ///
    /// This object never performs automatic removal
    /// on Drop.
    #[derive(Debug)]
    pub struct AttemptParent {
        root: CgroupObserver,
        parent: CgroupObserver,
        leaf: String,
        owner_uid: u32,
        removal_requested: bool,
    }

    impl AttemptParent {
        /// Allocates a fresh parent for a validated attempt.
        ///
        /// Existing directories are never silently adopted.
        pub fn provision(plan: &AttemptCgroupPlan, owner_uid: u32) -> ParentResult<Self> {
            if plan.driver() != CgroupDriver::CgroupFs {
                return Err(ParentError::UnsupportedDriver);
            }

            let leaf = plan.attempt_digest();

            if !valid_attempt_leaf(leaf) {
                return Err(ParentError::InvalidParentPlan);
            }

            let expected = format!("{ATTEMPT_ROOT}/{leaf}");

            if plan.kernel_parent().as_str() != expected || plan.docker_parent() != expected {
                return Err(ParentError::InvalidParentPlan);
            }

            Self::provision_named(leaf, owner_uid)
        }

        /// Internal allocation operation.
        ///
        /// Production callers must use provision()
        /// with a validated AttemptCgroupPlan.
        fn provision_named(leaf: &str, owner_uid: u32) -> ParentResult<Self> {
            if !valid_attempt_leaf(leaf) {
                return Err(ParentError::InvalidParentPlan);
            }

            // The sandbox's fixed execution UID must
            // never own the trusted parent hierarchy.
            if owner_uid == 65532 {
                return Err(ParentError::UnexpectedOwnership);
            }

            let root = CgroupObserver::open(CgroupPath::new(ATTEMPT_ROOT)?)?;

            root.ensure_current_directory()?;

            verify_trusted_owner(&root.directory, owner_uid)?;

            // mkdirat is exclusive. EEXIST is a
            // conflict, not authorization to reuse
            // an existing allocation.
            match mkdirat(&root.directory, leaf, Mode::from_bits_truncate(0o755)) {
                Ok(()) => {}

                Err(Errno::EXIST) => {
                    return Err(ParentError::AlreadyExists);
                }

                Err(error) => {
                    return Err(mutation_error(error));
                }
            }

            // From this point forward a resource may
            // exist even if verification fails.
            //
            // Never automatically roll back an
            // allocation whose identity could not
            // be established.
            let verified = (|| -> ParentResult<Self> {
                root.ensure_current_directory()?;

                let path = CgroupPath::new(&format!("{ATTEMPT_ROOT}/{leaf}"))?;

                let parent = CgroupObserver::open(path)?;

                verify_trusted_owner(&parent.directory, owner_uid)?;

                let allocated = open_child(&root.directory, leaf, true)?;

                ensure_cgroup2(&allocated)?;

                if directory_identity(&allocated)? != parent.identity {
                    return Err(ParentError::Observation(
                        CgroupObserverError::IdentityChanged,
                    ));
                }

                let events = parent.observe()?;

                if events.populated() {
                    return Err(ParentError::Populated);
                }

                if events.frozen() {
                    return Err(ParentError::Frozen);
                }

                Ok(Self {
                    root,
                    parent,
                    leaf: leaf.to_owned(),
                    owner_uid,
                    removal_requested: false,
                })
            })();

            verified.map_err(|error| ParentError::AllocationUncertain(Box::new(error)))
        }

        /// Returns the canonical kernel parent path.
        pub fn path(&self) -> &CgroupPath {
            self.parent.path()
        }

        /// Observes the original allocated hierarchy.
        pub fn observe(&self) -> ParentResult<CgroupEvents> {
            self.verify_identity()?;

            Ok(self.parent.observe()?)
        }

        /// Independently verifies the pinned root,
        /// parent identity and infrastructure ownership.
        fn verify_identity(&self) -> ParentResult<()> {
            if self.removal_requested {
                return Err(ParentError::OperationClosed);
            }

            self.root.ensure_current_directory()?;

            self.parent.ensure_current_directory()?;

            verify_trusted_owner(&self.root.directory, self.owner_uid)?;

            verify_trusted_owner(&self.parent.directory, self.owner_uid)?;

            let current = open_child(&self.root.directory, &self.leaf, true)?;

            ensure_cgroup2(&current)?;

            if directory_identity(&current)? != self.parent.identity {
                return Err(ParentError::Observation(
                    CgroupObserverError::IdentityChanged,
                ));
            }

            Ok(())
        }

        /// Removes exactly the original, empty parent.
        ///
        /// This is a low-level infrastructure operation.
        ///
        /// The caller must prevent concurrent starts,
        /// exec operations, external migrations and
        /// other lifecycle mutations before invoking it.
        ///
        /// Production callers must additionally verify
        /// container removal and lifecycle authorization.
        pub fn remove_empty(&mut self) -> ParentResult<()> {
            self.verify_identity()?;

            let events = self.parent.observe()?;

            if events.populated() {
                return Err(ParentError::Populated);
            }

            if events.frozen() {
                return Err(ParentError::Frozen);
            }

            self.verify_identity()?;

            // Record intent before mutating the
            // hierarchy.
            //
            // After this point automatic retry
            // is forbidden.
            self.removal_requested = true;

            unlinkat(&self.root.directory, self.leaf.as_str(), AtFlags::REMOVEDIR)
                .map_err(|error| ParentError::RemovalUncertain(Box::new(mutation_error(error))))?;

            let verified = (|| -> ParentResult<()> {
                self.root.ensure_current_directory()?;

                match open_child(&self.root.directory, &self.leaf, true) {
                    Err(CgroupObserverError::OpenFailed(std::io::ErrorKind::NotFound)) => Ok(()),

                    Ok(_) => Err(ParentError::Observation(
                        CgroupObserverError::IdentityChanged,
                    )),

                    Err(error) => Err(error.into()),
                }
            })();

            verified.map_err(|error| ParentError::RemovalUncertain(Box::new(error)))
        }
    }

    // -------------------------------------------------
    // Parent validation helpers
    // -------------------------------------------------

    fn valid_attempt_leaf(value: &str) -> bool {
        value.len() == 64
            && value
                .bytes()
                .all(|byte| byte.is_ascii_digit() || (b'a'..=b'f').contains(&byte))
    }

    fn verify_trusted_owner(directory: &File, expected_uid: u32) -> ParentResult<()> {
        let metadata = directory
            .metadata()
            .map_err(|_| CgroupObserverError::MetadataFailed)?;

        if !metadata.is_dir() {
            return Err(CgroupObserverError::WrongObjectType.into());
        }

        if metadata.uid() != expected_uid || expected_uid == 65532 {
            return Err(ParentError::UnexpectedOwnership);
        }

        // Disallow group or world write permission.
        if metadata.mode() & 0o022 != 0 {
            return Err(ParentError::UnexpectedPermissions);
        }

        Ok(())
    }

    fn mutation_error(error: Errno) -> ParentError {
        let error = std::io::Error::from_raw_os_error(error.raw_os_error());

        ParentError::MutationFailed(error.kind())
    }

    // -------------------------------------------------
    // Existing native observer regression tests
    // -------------------------------------------------

    #[cfg(test)]
    mod tests {
        use super::*;

        #[test]
        fn rejects_non_cgroup_filesystem() {
            let directory = File::open("/proc").unwrap();

            assert_eq!(
                ensure_cgroup2(&directory),
                Err(CgroupObserverError::WrongFilesystem),
            );
        }

        #[test]
        fn rejects_symbolic_link_components() {
            let directory = File::open("/proc").unwrap();

            assert!(matches!(
                open_child(&directory, "self", true,),
                Err(CgroupObserverError::OpenFailed(_))
            ));
        }

        #[test]
        #[ignore = "requires Linux host cgroup namespace"]
        fn observes_own_live_cgroup() {
            let membership = std::fs::read_to_string("/proc/self/cgroup").unwrap();

            let mut entries = membership
                .lines()
                .filter_map(|line| line.strip_prefix("0::"));

            let value = entries.next().expect("Missing cgroup v2 membership");

            assert!(entries.next().is_none(), "Ambiguous cgroup membership");

            let path = CgroupPath::new(value).unwrap();

            let observer = CgroupObserver::open(path).unwrap();

            let events = observer.observe().unwrap();

            assert!(
                events.populated(),
                "Own running process must populate cgroup"
            );

            assert!(!events.frozen(), "Executing test must not be frozen");

            println!("PASS genuine cgroup v2 filesystem");

            println!("PASS directory identity preserved");

            println!("PASS live kernel population evidence");

            println!("M05_NATIVE_CGROUP_OBSERVATION_OK");
        }
    }

    // -------------------------------------------------
    // Existing parent provisioning tests
    // -------------------------------------------------

    #[cfg(test)]
    mod provisioning_tests {
        use super::*;

        #[test]
        fn accepts_canonical_attempt_leaf_names() {
            for value in ["a".repeat(64), "0".repeat(64), "0123456789abcdef".repeat(4)] {
                assert!(valid_attempt_leaf(&value));
            }
        }

        #[test]
        fn rejects_invalid_attempt_leaf_names() {
            for value in [
                String::new(),
                ".".to_owned(),
                "..".to_owned(),
                "../attempt".to_owned(),
                "/attempt".to_owned(),
                "a".repeat(63),
                "a".repeat(65),
                "A".repeat(64),
                "g".repeat(64),
            ] {
                assert!(
                    !valid_attempt_leaf(&value),
                    "Invalid leaf accepted: {value}"
                );
            }
        }

        #[test]
        #[ignore = "requires administrator-provisioned writable Linux cgroup subtree"]
        fn provisions_and_removes_native_attempt_parent() {
            let digest = std::env::var("QUANTDESK_TEST_PARENT_DIGEST")
                .expect("Missing unique test parent digest");

            let owner_uid = std::env::var("QUANTDESK_TEST_OWNER_UID")
                .expect("Missing trusted owner UID")
                .parse::<u32>()
                .expect("Invalid owner UID");

            assert!(valid_attempt_leaf(&digest));

            println!("TEST_PARENT={ATTEMPT_ROOT}/{digest}");

            let mut parent = AttemptParent::provision_named(&digest, owner_uid).unwrap();

            let initial = parent.observe().unwrap();

            assert!(!initial.populated());

            assert!(!initial.frozen());

            println!("PASS exclusively allocated empty parent");

            assert!(matches!(
                AttemptParent::provision_named(&digest, owner_uid,),
                Err(ParentError::AlreadyExists)
            ));

            println!("PASS duplicate allocation rejected");

            parent.remove_empty().unwrap();

            assert!(matches!(
                parent.observe(),
                Err(ParentError::OperationClosed)
            ));

            assert!(matches!(
                parent.remove_empty(),
                Err(ParentError::OperationClosed)
            ));

            println!("PASS exact parent removed");

            println!("PASS duplicate removal rejected");

            println!("M05_NATIVE_PARENT_PROVISIONING_OK");
        }
    }
}

// -----------------------------------------------------
// Portable cgroup path validation tests
// -----------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn accepts_canonical_cgroup_paths() {
        for value in [
            "/docker/0123456789abcdef",
            "/quantdesk/attempt-001",
            "/system.slice/docker-abc.scope",
            "/quantdesk.slice/attempt@1.scope",
        ] {
            let path = CgroupPath::new(value).unwrap();

            assert_eq!(path.as_str(), value,);
        }
    }

    #[test]
    fn rejects_unsafe_or_noncanonical_paths() {
        for value in [
            "",
            "/",
            "relative",
            "//docker",
            "/docker/",
            "/docker//attempt",
            "/docker/./attempt",
            "/docker/../attempt",
            "/..",
            "/.",
            "/docker/with space",
            "/docker/é",
            "/docker/\0",
            "/docker/\n",
            "/docker\\attempt",
        ] {
            assert_eq!(
                CgroupPath::new(value),
                Err(CgroupObserverError::InvalidPath),
                "Accepted invalid path: {value:?}",
            );
        }
    }

    #[test]
    fn enforces_cgroup_path_limits() {
        let maximum_component = format!("/{}", "a".repeat(255));

        assert!(CgroupPath::new(&maximum_component).is_ok());

        let excessive_component = format!("/{}", "a".repeat(256));

        assert!(CgroupPath::new(&excessive_component).is_err());

        let maximum_depth = "/a".repeat(16);

        let excessive_depth = "/a".repeat(17);

        assert!(CgroupPath::new(&maximum_depth).is_ok());

        assert!(CgroupPath::new(&excessive_depth).is_err());

        let excessive_path = format!("/{0}/{0}/{0}/{0}/{0}", "a".repeat(250),);

        assert!(CgroupPath::new(&excessive_path).is_err());
    }
}

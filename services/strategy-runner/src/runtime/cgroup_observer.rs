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
pub use native::{AttemptParent, CgroupObserver, ParentError, ParentResult, TreeKillState};

#[cfg(target_os = "linux")]
mod native {
    use rustix::fs::{AtFlags, Mode, OFlags, fstatfs, mkdirat, open, openat, unlinkat};
    use std::fs::File;
    use std::io::Write;
    use std::os::unix::fs::MetadataExt;
    use std::thread;
    use std::time::Duration;
    use std::time::Instant;

    use rustix::io::Errno;

    use super::*;

    use crate::runtime::attempt_cgroup::{AttemptCgroupPlan, CgroupDriver};

    use crate::runtime::cgroup_events::{CgroupEvents, read_cgroup_events};

    use crate::runtime::cgroup_resources::{
        NativeResourceLimits, ResourceCounters, ResourceSnapshot, parse_cpu_max, parse_cpu_stat,
        parse_current_value, parse_memory_events, parse_pids_events, read_resource_document,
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

        /// Observe finite effective controller ceilings on the pinned child.
        pub fn observe_limits(&self) -> ObserverResult<NativeResourceLimits> {
            self.ensure_current_directory()?;
            let (cpu_quota_usec, cpu_period_usec) =
                parse_cpu_max(&self.read_resource_file("cpu.max")?)?;
            let limits = NativeResourceLimits {
                cpu_quota_usec,
                cpu_period_usec,
                memory_bytes: parse_current_value(&self.read_resource_file("memory.max")?)?,
                swap_bytes: parse_current_value(&self.read_resource_file("memory.swap.max")?)?,
                max_tasks: parse_current_value(&self.read_resource_file("pids.max")?)?,
            };
            self.ensure_current_directory()?;
            Ok(limits)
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
                "cpu.stat"
                    | "memory.current"
                    | "memory.events"
                    | "pids.current"
                    | "pids.events"
                    | "cpu.max"
                    | "memory.max"
                    | "memory.swap.max"
                    | "pids.max"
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
        KillAlreadyRequested,
        KillNotAcknowledged,
        KillUnresolved,
        KillWriteIncomplete,
        WorkerMembershipInvalid,
        WorkerInsideAttempt,
        DeadlineElapsed,
        KillUncertain(Box<ParentError>),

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
    /// Tracks the single permitted native termination
    /// mutation for an exclusively owned attempt.
    ///
    /// Acknowledged does not mean that all processes
    /// have exited.
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub enum TreeKillState {
        NotRequested,
        Uncertain,
        Acknowledged,
    }
    #[derive(Debug)]
    pub struct AttemptParent {
        root: CgroupObserver,
        parent: CgroupObserver,
        leaf: String,
        owner_uid: u32,
        removal_requested: bool,
        tree_kill_state: TreeKillState,
        #[cfg(test)]
        fail_kill_acknowledgement: bool,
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

        /// Pins an existing exact attempt parent, without allocating it.
        /// Recovery callers must separately establish exclusive fenced authority
        /// before using any mutation method on the returned object.
        pub(in crate::runtime) fn pin_for_recovery(
            plan: &AttemptCgroupPlan,
            owner_uid: u32,
        ) -> ParentResult<Option<Self>> {
            let leaf = plan.attempt_digest();
            let expected = format!("{ATTEMPT_ROOT}/{leaf}");
            if plan.driver() != CgroupDriver::CgroupFs
                || !valid_attempt_leaf(leaf)
                || plan.kernel_parent().as_str() != expected
                || plan.docker_parent() != expected
            {
                return Err(ParentError::InvalidParentPlan);
            }
            let root = CgroupObserver::open(CgroupPath::new(ATTEMPT_ROOT)?)?;
            root.ensure_current_directory()?;
            verify_trusted_owner(&root.directory, owner_uid)?;
            let child = match open_child(&root.directory, leaf, true) {
                Ok(child) => child,
                Err(CgroupObserverError::OpenFailed(std::io::ErrorKind::NotFound)) => {
                    root.ensure_current_directory()?;
                    return Ok(None);
                }
                Err(error) => return Err(error.into()),
            };
            ensure_cgroup2(&child)?;
            let parent = CgroupObserver::open(plan.kernel_parent().clone())?;
            if directory_identity(&child)? != parent.identity {
                return Err(CgroupObserverError::IdentityChanged.into());
            }
            let pinned = Self {
                root,
                parent,
                leaf: leaf.to_owned(),
                owner_uid,
                removal_requested: false,
                tree_kill_state: TreeKillState::NotRequested,
                #[cfg(test)]
                fail_kill_acknowledgement: false,
            };
            pinned.verify_identity()?;
            Ok(Some(pinned))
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
                    tree_kill_state: TreeKillState::NotRequested,
                    #[cfg(test)]
                    fail_kill_acknowledgement: false,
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

        /// Returns the historical state of the native
        /// process-tree termination request.
        pub fn tree_kill_state(&self) -> TreeKillState {
            self.tree_kill_state
        }

        /// Confirms that the trusted calling process
        /// is not inside the attempt it is about to kill.
        ///
        /// Requires trusted host cgroup namespace visibility.
        fn require_worker_outside_attempt(&self) -> ParentResult<()> {
            let file = File::open("/proc/self/cgroup")
                .map_err(|error| ParentError::MutationFailed(error.kind()))?;

            let bytes = read_resource_document(file).map_err(CgroupObserverError::from)?;

            let membership =
                std::str::from_utf8(&bytes).map_err(|_| ParentError::WorkerMembershipInvalid)?;

            let mut entries = membership
                .lines()
                .filter_map(|line| line.strip_prefix("0::"));

            let value = entries.next().ok_or(ParentError::WorkerMembershipInvalid)?;

            if entries.next().is_some() {
                return Err(ParentError::WorkerMembershipInvalid);
            }

            // The worker can legitimately belong to
            // the root cgroup of a trusted host.
            if value != "/" {
                CgroupPath::new(value).map_err(|_| ParentError::WorkerMembershipInvalid)?;
            }

            let target = self.path().as_str();

            if value == target
                || value
                    .strip_prefix(target)
                    .is_some_and(|suffix| suffix.starts_with('/'))
            {
                return Err(ParentError::WorkerInsideAttempt);
            }

            Ok(())
        }

        #[cfg(test)]
        pub(in crate::runtime) fn inject_kill_acknowledgement_failure(&mut self) {
            self.fail_kill_acknowledgement = true;
        }

        /// Requests native SIGKILL delivery to the
        /// complete exclusively owned attempt subtree.
        ///
        /// Preconditions:
        ///
        /// - The caller owns this exact attempt.
        /// - New starts, releases and exec operations
        ///   have been permanently prohibited.
        /// - External task migrations are prohibited.
        /// - No unrelated workload belongs to this subtree.
        /// - The worker operates in the trusted host
        ///   cgroup namespace.
        ///
        /// This method issues one kernel write.
        ///
        /// It never enumerates PIDs, performs Docker
        /// operations, removes cgroups or disposes sources.
        ///
        /// The deadline is checked around the operation.
        /// It cannot interrupt a blocked kernel syscall.
        ///
        /// Acknowledgement does not establish quiescence.
        pub fn request_tree_kill(&mut self, deadline: Instant) -> ParentResult<()> {
            if self.tree_kill_state != TreeKillState::NotRequested {
                return Err(ParentError::KillAlreadyRequested);
            }

            if Instant::now() >= deadline {
                return Err(ParentError::DeadlineElapsed);
            }

            self.verify_identity()?;

            self.require_worker_outside_attempt()?;

            // Open only the fixed kernel termination
            // interface relative to the original pinned
            // attempt parent directory.
            let descriptor = openat(
                &self.parent.directory,
                "cgroup.kill",
                OFlags::WRONLY | OFlags::NOFOLLOW | OFlags::CLOEXEC | OFlags::NONBLOCK,
                Mode::empty(),
            )
            .map_err(map_open_error)?;

            let mut kill_file = File::from(descriptor);

            ensure_cgroup2(&kill_file)?;

            let metadata = kill_file
                .metadata()
                .map_err(|_| CgroupObserverError::MetadataFailed)?;

            if !metadata.is_file() {
                return Err(CgroupObserverError::WrongObjectType.into());
            }

            if metadata.dev() != self.parent.identity.device {
                return Err(CgroupObserverError::IdentityChanged.into());
            }

            // Re-establish identity immediately before
            // issuing the destructive operation.
            self.verify_identity()?;

            self.require_worker_outside_attempt()?;

            if Instant::now() >= deadline {
                return Err(ParentError::DeadlineElapsed);
            }

            // Establish mutation intent BEFORE writing.
            //
            // Any error from this point forward leaves
            // an unresolved termination obligation.
            self.tree_kill_state = TreeKillState::Uncertain;

            let result = (|| -> ParentResult<()> {
                // One write syscall. Do not use write_all()
                // because a partial or interrupted write
                // must not result in automatic repetition.
                let written = kill_file
                    .write(b"1\n")
                    .map_err(|error| ParentError::MutationFailed(error.kind()))?;

                if written != 2 {
                    return Err(ParentError::KillWriteIncomplete);
                }

                drop(kill_file);

                #[cfg(test)]
                if self.fail_kill_acknowledgement {
                    return Err(ParentError::MutationFailed(std::io::ErrorKind::Other));
                }

                self.verify_identity()?;

                if Instant::now() >= deadline {
                    return Err(ParentError::DeadlineElapsed);
                }

                Ok(())
            })();

            match result {
                Ok(()) => {
                    self.tree_kill_state = TreeKillState::Acknowledged;

                    Ok(())
                }

                Err(error) => Err(ParentError::KillUncertain(Box::new(error))),
            }
        }

        /// Independently observes native process-tree
        /// quiescence following an acknowledged kill.
        ///
        /// Requires two consecutive observations of an
        /// empty and unfrozen attempt subtree, separated
        /// by a minimum observation interval.
        ///
        /// This operation is synchronous and must not
        /// block an asynchronous execution-runtime thread.
        ///
        /// It does not establish Docker container exit,
        /// authorize container removal or mutate resources.
        pub fn wait_for_tree_quiescence(&self, deadline: Instant) -> ParentResult<()> {
            const OBSERVATION_INTERVAL: Duration = Duration::from_millis(50);

            if self.tree_kill_state != TreeKillState::Acknowledged {
                return Err(ParentError::KillNotAcknowledged);
            }

            let mut first_empty: Option<Instant> = None;

            loop {
                if Instant::now() >= deadline {
                    return Err(ParentError::DeadlineElapsed);
                }

                // observe() independently verifies
                // trusted ownership and directory identity.
                let events = self.observe()?;

                let observed_at = Instant::now();

                if observed_at >= deadline {
                    return Err(ParentError::DeadlineElapsed);
                }

                if !events.populated() && !events.frozen() {
                    if let Some(previous) = first_empty {
                        if observed_at.saturating_duration_since(previous) >= OBSERVATION_INTERVAL {
                            return Ok(());
                        }
                    } else {
                        first_empty = Some(observed_at);
                    }
                } else {
                    // A nonempty or frozen observation
                    // invalidates previous empty evidence.
                    first_empty = None;
                }

                let remaining = deadline.saturating_duration_since(Instant::now());

                thread::sleep(OBSERVATION_INTERVAL.min(remaining));
            }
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
            if self.tree_kill_state == TreeKillState::Uncertain {
                return Err(ParentError::KillUnresolved);
            }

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
        // -------------------------------------------------
        // E6.3a — Native process-tree termination acceptance
        // -------------------------------------------------

        /// Owns only a process explicitly spawned by
        /// this trusted acceptance test.
        ///
        /// Prevents test failures from leaving these
        /// bounded test processes unnecessarily alive.
        struct AcceptanceChild {
            child: std::process::Child,
        }

        impl AcceptanceChild {
            fn spawn() -> Self {
                let child = std::process::Command::new("/bin/sleep")
                    .arg("30")
                    .stdin(std::process::Stdio::null())
                    .stdout(std::process::Stdio::null())
                    .stderr(std::process::Stdio::null())
                    .spawn()
                    .unwrap();

                Self { child }
            }

            fn id(&self) -> u32 {
                self.child.id()
            }

            fn assert_running(&mut self) {
                assert!(
                    self.child.try_wait().unwrap().is_none(),
                    "Expected live acceptance process",
                );
            }

            fn wait_for_sigkill(&mut self, deadline: Instant) {
                use std::os::unix::process::ExitStatusExt;

                loop {
                    if let Some(status) = self.child.try_wait().unwrap() {
                        assert_eq!(status.signal(), Some(9), "Expected native SIGKILL",);

                        return;
                    }

                    assert!(
                        Instant::now() < deadline,
                        "Acceptance process did not terminate",
                    );

                    thread::sleep(Duration::from_millis(10));
                }
            }
        }

        impl Drop for AcceptanceChild {
            fn drop(&mut self) {
                if matches!(self.child.try_wait(), Ok(None)) {
                    let _ = self.child.kill();

                    let _ = self.child.wait();
                }
            }
        }

        /// Allocates a test-only descendant inside the
        /// exclusively allocated attempt parent.
        ///
        /// This helper is not compiled into the
        /// production runtime.
        fn create_acceptance_descendant(parent: &AttemptParent, name: &str) -> CgroupObserver {
            assert!(matches!(name, "child-a" | "child-b"),);

            parent.verify_identity().unwrap();

            mkdirat(
                &parent.parent.directory,
                name,
                Mode::from_bits_truncate(0o755),
            )
            .unwrap();

            let path = CgroupPath::new(&format!("{}/{}", parent.path().as_str(), name,)).unwrap();

            let observer = CgroupObserver::open(path).unwrap();

            verify_trusted_owner(&observer.directory, parent.owner_uid).unwrap();

            let events = observer.observe().unwrap();

            assert!(!events.populated());

            assert!(!events.frozen());

            observer
        }

        /// Moves only a process owned by this acceptance
        /// test into an already verified test descendant.
        ///
        /// Production researcher membership is established
        /// by Docker and the existing native binding layer.
        fn attach_acceptance_child(observer: &CgroupObserver, child: &mut AcceptanceChild) {
            child.assert_running();

            observer.ensure_current_directory().unwrap();

            let descriptor = openat(
                &observer.directory,
                "cgroup.procs",
                OFlags::WRONLY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
                Mode::empty(),
            )
            .unwrap();

            let mut file = File::from(descriptor);

            ensure_cgroup2(&file).unwrap();

            let metadata = file.metadata().unwrap();

            assert!(metadata.is_file());

            assert_eq!(metadata.dev(), observer.identity.device,);

            let value = format!("{}\n", child.id());

            assert_eq!(file.write(value.as_bytes()).unwrap(), value.len(),);

            drop(file);

            let membership =
                std::fs::read_to_string(format!("/proc/{}/cgroup", child.id(),)).unwrap();

            let expected = format!("0::{}", observer.path().as_str(),);

            assert!(
                membership.lines().any(|line| { line == expected }),
                "Process membership was not established",
            );

            observer.ensure_current_directory().unwrap();

            assert!(observer.observe().unwrap().populated(),);

            child.assert_running();
        }

        #[test]
        #[ignore = "requires trusted writable host cgroup namespace"]
        fn terminates_owned_native_process_tree() {
            let digest = std::env::var("QUANTDESK_TEST_PARENT_DIGEST")
                .expect("Missing unique test parent digest");

            let owner_uid = std::env::var("QUANTDESK_TEST_OWNER_UID")
                .expect("Missing trusted owner UID")
                .parse::<u32>()
                .expect("Invalid trusted owner UID");

            assert!(valid_attempt_leaf(&digest));

            let mut parent = AttemptParent::provision_named(&digest, owner_uid).unwrap();

            println!("TERMINATION_TEST_PARENT={}", parent.path().as_str(),);

            assert_eq!(parent.tree_kill_state(), TreeKillState::NotRequested,);

            assert!(matches!(
                parent.wait_for_tree_quiescence(Instant::now() + Duration::from_secs(1),),
                Err(ParentError::KillNotAcknowledged),
            ),);

            // An already expired deadline must not
            // authorize a termination mutation.
            assert!(matches!(
                parent.request_tree_kill(Instant::now(),),
                Err(ParentError::DeadlineElapsed),
            ),);

            assert_eq!(parent.tree_kill_state(), TreeKillState::NotRequested,);

            println!("PASS expired deadline prevents mutation");

            let first_group = create_acceptance_descendant(&parent, "child-a");

            let second_group = create_acceptance_descendant(&parent, "child-b");

            let mut first = AcceptanceChild::spawn();

            let mut second = AcceptanceChild::spawn();

            // This unrelated test process remains
            // outside the attempt being terminated.
            let mut outside = AcceptanceChild::spawn();

            attach_acceptance_child(&first_group, &mut first);

            attach_acceptance_child(&second_group, &mut second);

            parent.require_worker_outside_attempt().unwrap();

            let initial = parent.observe().unwrap();

            assert!(initial.populated());

            assert!(!initial.frozen());

            outside.assert_running();

            println!("PASS exclusive attempt contains live descendants");

            // A single native termination mutation.
            parent
                .request_tree_kill(Instant::now() + Duration::from_secs(5))
                .unwrap();

            assert_eq!(parent.tree_kill_state(), TreeKillState::Acknowledged,);

            println!("PASS native process-tree kill acknowledged");

            // A second mutation must never be issued.
            assert!(matches!(
                parent.request_tree_kill(Instant::now() + Duration::from_secs(5),),
                Err(ParentError::KillAlreadyRequested),
            ),);

            println!("PASS duplicate termination rejected");

            // Independently verify stable native
            // quiescence of the complete subtree.
            parent
                .wait_for_tree_quiescence(Instant::now() + Duration::from_secs(5))
                .unwrap();

            assert!(!first_group.observe().unwrap().populated(),);

            assert!(!second_group.observe().unwrap().populated(),);

            let exit_deadline = Instant::now() + Duration::from_secs(3);

            first.wait_for_sigkill(exit_deadline);

            second.wait_for_sigkill(exit_deadline);

            outside.assert_running();

            println!("PASS all owned descendants terminated");

            println!("PASS unrelated process remains alive");

            println!("PASS repeated native quiescence verified");

            // Remove only the two test-created
            // descendant cgroups.
            first_group.ensure_current_directory().unwrap();

            second_group.ensure_current_directory().unwrap();

            parent.verify_identity().unwrap();

            drop(first_group);

            drop(second_group);

            unlinkat(&parent.parent.directory, "child-a", AtFlags::REMOVEDIR).unwrap();

            unlinkat(&parent.parent.directory, "child-b", AtFlags::REMOVEDIR).unwrap();

            // Reuse our existing independently verified
            // parent removal mechanism.
            parent.remove_empty().unwrap();

            assert!(matches!(
                parent.observe(),
                Err(ParentError::OperationClosed),
            ),);

            assert!(matches!(
                parent.remove_empty(),
                Err(ParentError::OperationClosed),
            ),);

            outside.assert_running();

            println!("PASS verified attempt parent removal");

            println!("M05_E63A_NATIVE_TREE_TERMINATION_OK");
        }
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

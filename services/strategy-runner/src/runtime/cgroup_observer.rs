//! Phase 6.4F.2B.1 — Native Linux cgroup observation.
//!
//! Read-only observation using safe Rust syscall wrappers.
//!
//! Observation establishes the state of a cgroup directory,
//! not its authorization or binding to a Docker attempt.
//! Attempt binding and lifecycle integration remain separate.

use std::error::Error;
use std::fmt;

use super::cgroup_events::CgroupEventsError;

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
pub use native::CgroupObserver;

#[cfg(target_os = "linux")]
mod native {
    use std::fs::File;
    use std::os::unix::fs::MetadataExt;

    use rustix::fs::{Mode, OFlags, fstatfs, open, openat};

    use rustix::io::Errno;

    use super::*;

    use crate::runtime::cgroup_events::{CgroupEvents, read_cgroup_events};

    const CGROUP_ROOT: &str = "/sys/fs/cgroup";

    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    struct DirectoryIdentity {
        device: u64,
        inode: u64,
    }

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
                open_child(&directory, "self", true),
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
}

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

            assert_eq!(path.as_str(), value);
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

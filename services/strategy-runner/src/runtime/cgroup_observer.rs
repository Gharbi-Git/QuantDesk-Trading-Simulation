//! Phase 6.4F.2B.1 — Native Linux cgroup observation.
//!
//! Observes a trusted cgroup directory without modifying it.
//!
//! A successful observation establishes the state of
//! that directory at observation time. It does not yet
//! prove that a specific Docker attempt belongs to it.
//!
//! Attempt binding and lifecycle integration are separate.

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
/// Example:
/// /quantdesk.slice/quantdesk-attempt.scope
///
/// This is not a general-purpose host filesystem path.
/// Construction does not grant authorization.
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
    use std::ffi::CString;
    use std::fs::{File, OpenOptions};
    use std::mem::MaybeUninit;

    use std::os::fd::{AsRawFd, FromRawFd};

    use std::os::unix::fs::{MetadataExt, OpenOptionsExt};

    use super::*;

    use crate::runtime::cgroup_events::{CgroupEvents, read_cgroup_events};

    const CGROUP_ROOT: &str = "/sys/fs/cgroup";

    const CGROUP2_MAGIC: libc::c_long = 0x6367_7270;

    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    struct DirectoryIdentity {
        device: u64,
        inode: u64,
    }

    /// Holds a directory descriptor for the observed
    /// cgroup for the lifetime of this object.
    ///
    /// Must be created by trusted worker code.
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

        /// Read a fresh kernel observation.
        ///
        /// Revalidate the directory before and after
        /// reading to detect disappearance or replacement.
        ///
        /// A populated=false observation does not
        /// authorize cleanup by itself.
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
        let mut directory = OpenOptions::new()
            .read(true)
            .custom_flags(libc::O_DIRECTORY | libc::O_NOFOLLOW)
            .open(CGROUP_ROOT)
            .map_err(|error| CgroupObserverError::OpenFailed(error.kind()))?;

        ensure_cgroup2(&directory)?;

        let root_identity = directory_identity(&directory)?;

        for component in path.as_str().trim_start_matches('/').split('/') {
            // Every component is opened relative to
            // the previously opened directory.
            //
            // No component may be a symbolic link.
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

        let name = CString::new(name).map_err(|_| CgroupObserverError::InvalidPath)?;

        let mut flags = libc::O_RDONLY | libc::O_CLOEXEC | libc::O_NOFOLLOW | libc::O_NONBLOCK;

        if directory_only {
            flags |= libc::O_DIRECTORY;
        }

        // SAFETY:
        // parent remains open throughout openat.
        // name is a valid NUL-terminated C string.
        // O_CREAT is not used.
        let fd = unsafe { libc::openat(parent.as_raw_fd(), name.as_ptr(), flags) };

        if fd < 0 {
            return Err(CgroupObserverError::OpenFailed(
                std::io::Error::last_os_error().kind(),
            ));
        }

        // SAFETY:
        // openat returned a fresh owned descriptor.
        // File takes ownership and closes it on drop.
        Ok(unsafe { File::from_raw_fd(fd) })
    }

    fn ensure_cgroup2(file: &File) -> ObserverResult<()> {
        let mut information = MaybeUninit::<libc::statfs>::uninit();

        // SAFETY:
        // file is a valid owned descriptor.
        // information points to writable storage
        // of the required type and size.
        let result = unsafe { libc::fstatfs(file.as_raw_fd(), information.as_mut_ptr()) };

        if result != 0 {
            return Err(CgroupObserverError::MetadataFailed);
        }

        // SAFETY:
        // fstatfs returned success and initialized
        // the statfs structure.
        let information = unsafe { information.assume_init() };

        if information.f_type != CGROUP2_MAGIC {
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

            // /proc/self is a kernel-provided
            // symbolic link to this process.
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

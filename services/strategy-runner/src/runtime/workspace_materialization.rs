//! Linux-only private workspace materialization.
//!
//! Phase 6.3D reconstructs fully validated source
//! workspaces beneath a trusted private staging root.
//!
//! The staging root and its ancestors must be controlled
//! exclusively by trusted infrastructure.
//!
//! This module does not launch processes or containers.
//! Cleanup is permitted only before sandbox creation
//! or after verified sandbox termination and unmounting.

use std::fs::{self, DirBuilder, File, OpenOptions};
use std::io::{self, Write};
use std::os::unix::fs::{DirBuilderExt, MetadataExt, OpenOptionsExt, PermissionsExt};
use std::path::{Path, PathBuf};

use super::validated_workspace::ValidatedWorkspace;
use super::workspace_manifest::validate_identifier;
mod source_verification;
pub use source_verification::{VerifiedLocalSource, stage_verified_source, verify_existing_source, verify_existing_source_layout};
const PRIVATE_DIRECTORY_MODE: u32 = 0o700;
const SOURCE_DIRECTORY_MODE: u32 = 0o755;
const INITIAL_FILE_MODE: u32 = 0o600;
const FINAL_FILE_MODE: u32 = 0o444;

#[derive(Debug)]
pub struct StagingRoot {
    path: PathBuf,
    directory: File,
    owner_uid: u32,
}

impl StagingRoot {
    /// Opens an existing, trusted, private Linux directory.
    ///
    /// The configured path must be absolute, canonical,
    /// owned by the effective worker identity and mode 0700.
    pub fn open(path: &Path) -> io::Result<Self> {
        let owner_uid = effective_uid()?;

        if owner_uid == 0 {
            return Err(permission_error("Workspace staging must not run as root."));
        }

        if !path.is_absolute() {
            return Err(invalid_input("Staging root must be an absolute path."));
        }

        if fs::canonicalize(path)? != path {
            return Err(invalid_input("Staging root must be canonical."));
        }

        verify_private_metadata(&fs::symlink_metadata(path)?, owner_uid)?;

        let directory = File::open(path)?;

        let root = Self {
            path: path.to_path_buf(),
            directory,
            owner_uid,
        };

        root.verify()?;

        Ok(root)
    }

    pub fn path(&self) -> &Path {
        &self.path
    }

    fn verify(&self) -> io::Result<()> {
        if fs::canonicalize(&self.path)? != self.path {
            return Err(permission_error("Staging root path has changed."));
        }

        let current = fs::symlink_metadata(&self.path)?;

        verify_private_metadata(&current, self.owner_uid)?;

        verify_same_identity(&self.directory.metadata()?, &current)
    }

    /// Materializes an authorized and fully validated
    /// workspace into a new private attempt directory.
    ///
    /// The attempt identity is supplied by trusted
    /// infrastructure, not directly by the researcher.
    pub fn stage(
        &self,
        attempt_id: &str,
        workspace: &ValidatedWorkspace<'_>,
        entry_point_file_id: &str,
        expected_entry_point_path: &str,
    ) -> io::Result<StagedWorkspace<'_>> {
        validate_identifier(attempt_id).map_err(invalid_input)?;

        let entry_point = workspace
            .verify_python_entry_point(entry_point_file_id, expected_entry_point_path)
            .map_err(invalid_input)?
            .to_owned();

        self.verify()?;

        // Prefix the trusted attempt identity.
        // This directory must never be reused.
        let attempt_path = self.path.join(format!("attempt-{attempt_id}"));

        // Atomic, non-recursive directory allocation.
        //
        // If the directory already exists, return an
        // error without touching its contents.
        DirBuilder::new()
            .mode(PRIVATE_DIRECTORY_MODE)
            .create(&attempt_path)?;

        // Once allocation succeeds, any uncertainty
        // while establishing directory identity must
        // be surfaced for trusted reconciliation.
        let attempt_directory =
            establish_attempt_identity(&attempt_path, self.owner_uid).map_err(|error| {
                io::Error::other(format!(
                    "Attempt {attempt_id} requires reconciliation: {error}"
                ))
            })?;

        let source_path = attempt_path.join("workspace");

        let mut staged = StagedWorkspace {
            root: self,
            attempt_id: attempt_id.to_owned(),
            attempt_path,
            attempt_directory,
            source_path,
            source_digest: workspace.digest().to_owned(),
            entry_point,
            cleaned: false,
        };

        // A preparation failure must not produce a
        // successfully staged workspace.
        if let Err(preparation_error) = populate_workspace(&staged.source_path, workspace) {
            return match staged.cleanup() {
                Ok(()) => Err(preparation_error),

                Err(cleanup_error) => Err(io::Error::other(format!(
                    "Attempt {attempt_id} preparation failed: \
                         {preparation_error}; \
                         cleanup uncertain: {cleanup_error}"
                ))),
            };
        }

        Ok(staged)
    }
}

/// An exclusively allocated Linux staging directory.
///
/// This handle does not authorize execution.
///
/// Automatic deletion on Drop is deliberately avoided.
/// Future sandbox lifecycle management must verify
/// process termination and unmounting before cleanup.
#[derive(Debug)]
pub struct StagedWorkspace<'a> {
    root: &'a StagingRoot,
    attempt_id: String,
    attempt_path: PathBuf,
    attempt_directory: File,
    source_path: PathBuf,
    source_digest: String,
    entry_point: String,
    cleaned: bool,
}

impl StagedWorkspace<'_> {
    pub fn attempt_id(&self) -> &str {
        &self.attempt_id
    }

    pub fn attempt_path(&self) -> &Path {
        &self.attempt_path
    }

    pub fn source_path(&self) -> Option<&Path> {
        if self.cleaned {
            None
        } else {
            Some(&self.source_path)
        }
    }

    pub fn source_digest(&self) -> &str {
        &self.source_digest
    }

    pub fn entry_point(&self) -> &str {
        &self.entry_point
    }

    pub fn is_cleaned(&self) -> bool {
        self.cleaned
    }

    /// Removes the staging directory after verifying
    /// that it still identifies the original attempt.
    ///
    /// This operation must never be invoked while
    /// an execution sandbox can access the workspace.
    ///
    /// Repeated cleanup through a successfully cleaned
    /// handle is safe and performs no further deletion.
    pub fn cleanup(&mut self) -> io::Result<()> {
        if self.cleaned {
            return Ok(());
        }

        self.root.verify()?;

        let current = fs::symlink_metadata(&self.attempt_path)?;

        verify_private_metadata(&current, self.root.owner_uid)?;

        verify_same_identity(&self.attempt_directory.metadata()?, &current)?;

        fs::remove_dir_all(&self.attempt_path)?;

        match fs::symlink_metadata(&self.attempt_path) {
            Err(error) if error.kind() == io::ErrorKind::NotFound => {
                self.cleaned = true;
                Ok(())
            }

            Ok(_) => Err(io::Error::other(
                "Attempt directory still exists after cleanup.",
            )),

            Err(error) => Err(error),
        }
    }
}

fn establish_attempt_identity(path: &Path, owner_uid: u32) -> io::Result<File> {
    // Normalize permissions in case the worker's
    // umask removed any owner permission bits.
    fs::set_permissions(path, fs::Permissions::from_mode(PRIVATE_DIRECTORY_MODE))?;

    let before = fs::symlink_metadata(path)?;

    verify_private_metadata(&before, owner_uid)?;

    let directory = File::open(path)?;

    verify_same_identity(&before, &directory.metadata()?)?;

    Ok(directory)
}

fn populate_workspace(source_path: &Path, workspace: &ValidatedWorkspace<'_>) -> io::Result<()> {
    create_source_directory(source_path)?;

    let mut directories: Vec<_> = workspace
        .entries()
        .filter(|entry| entry.is_folder())
        .collect();

    // Parents must exist before their children.
    // Node identifier order does not determine
    // physical directory creation order.
    directories.sort_by_key(|entry| entry.relative_path().split('/').count());

    for directory in directories {
        let destination = source_path.join(directory.relative_path());

        create_source_directory(&destination)?;
    }

    for entry in workspace.entries().filter(|entry| entry.is_file()) {
        let bytes = workspace
            .file_bytes(entry.id())
            .ok_or_else(|| io::Error::other("Validated source bytes are unavailable."))?;

        let destination = source_path.join(entry.relative_path());

        write_source_file(&destination, bytes)?;
    }

    Ok(())
}

fn create_source_directory(path: &Path) -> io::Result<()> {
    DirBuilder::new()
        .mode(PRIVATE_DIRECTORY_MODE)
        .create(path)?;

    fs::set_permissions(path, fs::Permissions::from_mode(SOURCE_DIRECTORY_MODE))
}

fn write_source_file(path: &Path, bytes: &[u8]) -> io::Result<()> {
    // create_new is atomic and rejects existing
    // files, including dangling symbolic links.
    let mut file = OpenOptions::new()
        .write(true)
        .create_new(true)
        .mode(INITIAL_FILE_MODE)
        .open(path)?;

    file.write_all(bytes)?;
    file.flush()?;

    let metadata = file.metadata()?;

    if !metadata.is_file() || metadata.nlink() != 1 || metadata.len() != bytes.len() as u64 {
        return Err(io::Error::other(
            "Unexpected materialized source file metadata.",
        ));
    }

    // Apply permissions using the open file handle.
    file.set_permissions(fs::Permissions::from_mode(FINAL_FILE_MODE))?;

    let final_metadata = file.metadata()?;

    if final_metadata.mode() & 0o7777 != FINAL_FILE_MODE {
        return Err(permission_error("Source file permissions are incorrect."));
    }

    Ok(())
}

fn verify_private_metadata(metadata: &fs::Metadata, owner_uid: u32) -> io::Result<()> {
    if !metadata.is_dir() {
        return Err(permission_error(
            "Private staging path must be a real directory.",
        ));
    }

    if metadata.uid() != owner_uid {
        return Err(permission_error(
            "Private staging directory owner mismatch.",
        ));
    }

    if metadata.mode() & 0o7777 != PRIVATE_DIRECTORY_MODE {
        return Err(permission_error(
            "Private staging directory must use mode 0700.",
        ));
    }

    Ok(())
}

fn verify_same_identity(original: &fs::Metadata, current: &fs::Metadata) -> io::Result<()> {
    if original.dev() != current.dev() || original.ino() != current.ino() {
        return Err(permission_error("Staging directory identity has changed."));
    }

    Ok(())
}

fn effective_uid() -> io::Result<u32> {
    let status = fs::read_to_string("/proc/self/status")?;

    let uid_line = status
        .lines()
        .find_map(|line| line.strip_prefix("Uid:"))
        .ok_or_else(|| io::Error::other("Linux process UID information is missing."))?;

    // Linux Uid fields:
    // real, effective, saved-set and filesystem UID.
    let effective = uid_line
        .split_whitespace()
        .nth(1)
        .ok_or_else(|| io::Error::other("Linux effective UID is unavailable."))?;

    effective
        .parse::<u32>()
        .map_err(|_| io::Error::other("Invalid Linux effective UID."))
}

fn invalid_input(error: impl std::fmt::Display) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidInput, error.to_string())
}

fn permission_error(message: &'static str) -> io::Error {
    io::Error::new(io::ErrorKind::PermissionDenied, message)
}

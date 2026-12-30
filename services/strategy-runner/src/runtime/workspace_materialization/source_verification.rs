//! Independently verified local source preparation.
//!
//! Reuses the existing validated-workspace materializer.
//! No additional archive extraction implementation is
//! introduced here.
//!
//! All paths and their ancestors must remain exclusively
//! controlled by trusted infrastructure throughout
//! materialization and verification.
//!
//! This module does not allocate Docker volumes,
//! authorize execution or issue TrustedStagingReceipt.
//!
//! Local filesystem verification alone does not prove
//! the contents or ownership of a Docker volume.

use std::collections::BTreeMap;
use std::fs::{self, File, Metadata};
use std::io::{self, Read};
use std::os::unix::fs::MetadataExt;
use std::path::{Path, PathBuf};

use rustix::fs::{Mode, OFlags, open};

use super::{
    FINAL_FILE_MODE, SOURCE_DIRECTORY_MODE, StagedWorkspace, StagingRoot, invalid_input,
    permission_error, verify_private_metadata, verify_same_identity,
};

use crate::runtime::docker_source::SourceVolumePlan;

use crate::runtime::validated_workspace::{ValidatedWorkspace, ValidatedWorkspaceEntry};

/// Locally materialized source bound to one immutable
/// source volume plan.
///
/// The original source directory remains pinned by
/// an open directory handle.
///
/// This is not a Docker staging receipt and does not
/// authorize container creation or execution.
///
/// No automatic resource deletion occurs on Drop.
#[derive(Debug)]
pub struct VerifiedLocalSource<'a> {
    plan: SourceVolumePlan,

    staged: StagedWorkspace<'a>,

    source_directory: File,
}

impl VerifiedLocalSource<'_> {
    /// Original immutable source volume plan.
    pub fn plan(&self) -> &SourceVolumePlan {
        &self.plan
    }

    /// Original private attempt directory.
    pub fn attempt_path(&self) -> &Path {
        self.staged.attempt_path()
    }

    /// Local materialized workspace path.
    ///
    /// This is not an authorized Docker host mount
    /// path. It belongs to trusted preparation only.
    pub fn source_path(&self) -> Option<&Path> {
        self.staged.source_path()
    }

    pub fn is_cleaned(&self) -> bool {
        self.staged.is_cleaned()
    }

    /// Independently rechecks the current source tree
    /// against the original validated workspace.
    ///
    /// Verification is performed under the trusted,
    /// exclusively controlled staging-root assumption.
    ///
    /// This is not a race-proof verifier for directories
    /// concurrently writable by untrusted processes.
    pub fn verify_contents(&self, workspace: &ValidatedWorkspace<'_>) -> io::Result<()> {
        verify_workspace_binding(&self.plan, workspace)?;

        if self.staged.source_digest() != self.plan.archive_digest()
            || self.staged.entry_point() != self.plan.entry_point_path()
            || self.staged.attempt_id() != self.plan.attempt().attempt_id()
        {
            return Err(invalid_input("Original staged source binding differs."));
        }

        let source_path = self
            .staged
            .source_path()
            .ok_or_else(|| invalid_input("Source has already been cleaned."))?;

        // The immutable plan determines the exact
        // expected relative source directory.
        let expected_path = self.staged.root.path().join(self.plan.subpath());

        if source_path != expected_path.as_path() {
            return Err(invalid_input("Unexpected staged workspace path."));
        }

        // Verify the original staging root and
        // allocated attempt directory.
        self.verify_attempt_identity()?;

        let owner_uid = self.staged.root.owner_uid;

        let attempt_metadata = self.staged.attempt_directory.metadata()?;

        let expected_device = attempt_metadata.dev();

        // Ensure the workspace root has not been
        // replaced since original preparation.
        self.verify_source_identity()?;

        verify_workspace_tree(source_path, workspace, owner_uid, expected_device)?;

        // Repeat original directory identity checks
        // before accepting the verification result.
        self.verify_source_identity()?;

        self.verify_attempt_identity()?;

        Ok(())
    }

    fn verify_attempt_identity(&self) -> io::Result<()> {
        self.staged.root.verify()?;

        let current = fs::symlink_metadata(self.staged.attempt_path())?;

        verify_private_metadata(&current, self.staged.root.owner_uid)?;

        verify_same_identity(&self.staged.attempt_directory.metadata()?, &current)
    }

    fn verify_source_identity(&self) -> io::Result<()> {
        let source_path = self
            .staged
            .source_path()
            .ok_or_else(|| invalid_input("Source has already been cleaned."))?;

        let observed = fs::symlink_metadata(source_path)?;

        let original = self.source_directory.metadata()?;

        verify_same_identity(&original, &observed)
    }

    /// Explicit preparation resource disposal.
    ///
    /// The caller must establish that no sandbox,
    /// provisioner or transfer operation can still
    /// access this source directory.
    ///
    /// This operation is not Docker volume disposal
    /// and is not production reconciliation.
    pub fn cleanup(&mut self) -> io::Result<()> {
        self.staged.cleanup()
    }
}

/// Materializes one validated immutable workspace,
/// binds it to the supplied source plan, and verifies
/// the resulting source tree independently.
///
/// If verification fails after allocation, the
/// original attempt directory is retained for trusted
/// diagnosis. The caller must not automatically
/// retry preparation or adopt an existing directory.
///
/// The trusted caller must retain the execution
/// identity and original source specification.
///
/// No Docker operation occurs in this function.
pub fn stage_verified_source<'a>(
    root: &'a StagingRoot,
    plan: SourceVolumePlan,
    workspace: &ValidatedWorkspace<'_>,
) -> io::Result<VerifiedLocalSource<'a>> {
    // Reject mismatched archive or selected entry
    // point before filesystem allocation.
    verify_workspace_binding(&plan, workspace)?;

    let staged = root.stage(
        plan.attempt().attempt_id(),
        workspace,
        plan.entry_point_file_id(),
        plan.entry_point_path(),
    )?;

    let attempt_path = staged.attempt_path().to_path_buf();

    // All failures after successful allocation
    // preserve the original directory rather than
    // silently deleting uncertain resources.
    let result = (|| {
        let source_path = staged
            .source_path()
            .ok_or_else(|| invalid_input("Prepared source path unavailable."))?;

        let descriptor = open(
            source_path,
            OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
            Mode::empty(),
        )?;

        let source_directory = File::from(descriptor);

        let verified = VerifiedLocalSource {
            plan,
            staged,
            source_directory,
        };

        verified.verify_contents(workspace)?;

        Ok(verified)
    })();

    result.map_err(|error: io::Error| {
        io::Error::other(format!(
            "Source verification failed after allocation \
             at {}; trusted reconciliation required: {error}",
            attempt_path.display(),
        ))
    })
}

/// Establishes the source-plan association without
/// filesystem mutations.
fn verify_workspace_binding(
    plan: &SourceVolumePlan,
    workspace: &ValidatedWorkspace<'_>,
) -> io::Result<()> {
    if plan.archive_digest() != workspace.digest() {
        return Err(invalid_input(
            "Source plan archive digest differs \
             from the validated workspace.",
        ));
    }

    workspace
        .verify_python_entry_point(plan.entry_point_file_id(), plan.entry_point_path())
        .map_err(invalid_input)?;

    Ok(())
}

/// Verifies the entire materialized tree against
/// the already validated archive representation.
///
/// No filesystem object is accepted simply because
/// it exists beneath the workspace directory.
///
/// Every observed object must correspond to an
/// expected validated workspace entry.
fn verify_workspace_tree(
    source_path: &Path,
    workspace: &ValidatedWorkspace<'_>,
    owner_uid: u32,
    expected_device: u64,
) -> io::Result<()> {
    let root_metadata = fs::symlink_metadata(source_path)?;

    verify_directory(&root_metadata, owner_uid, expected_device)?;

    let mut expected: BTreeMap<&str, &ValidatedWorkspaceEntry> = workspace
        .entries()
        .map(|entry| (entry.relative_path(), entry))
        .collect();

    // Traverse only directories already known
    // to the validated workspace.
    //
    // No recursive traversal of unexpected
    // directories occurs.
    let mut pending: Vec<(PathBuf, String)> = vec![(source_path.to_path_buf(), String::new())];

    while let Some((directory, relative_directory)) = pending.pop() {
        let directory_metadata = fs::symlink_metadata(&directory)?;

        verify_directory(&directory_metadata, owner_uid, expected_device)?;

        for observed in fs::read_dir(&directory)? {
            let observed = observed?;

            let filename = observed
                .file_name()
                .into_string()
                .map_err(|_| invalid_input("Non-UTF-8 materialized filename."))?;

            let relative_path = if relative_directory.is_empty() {
                filename
            } else {
                format!("{relative_directory}/{filename}")
            };

            // Immediately reject unexpected
            // objects. This also bounds traversal
            // by the validated source entry count.
            let entry = expected
                .remove(relative_path.as_str())
                .ok_or_else(|| invalid_input("Unexpected materialized source entry."))?;

            let observed_path = observed.path();

            let metadata = fs::symlink_metadata(&observed_path)?;

            if entry.is_folder() {
                verify_directory(&metadata, owner_uid, expected_device)?;

                pending.push((observed_path, relative_path));
            } else if entry.is_file() {
                let expected_bytes = workspace
                    .file_bytes(entry.id())
                    .ok_or_else(|| invalid_input("Validated source bytes unavailable."))?;

                verify_file(
                    &observed_path,
                    &metadata,
                    expected_bytes,
                    owner_uid,
                    expected_device,
                )?;
            } else {
                return Err(invalid_input("Unsupported validated workspace node."));
            }
        }
    }

    // No expected file or empty directory may
    // silently disappear from the staged tree.
    if !expected.is_empty() {
        return Err(invalid_input(
            "Expected materialized source entries \
             are missing.",
        ));
    }

    Ok(())
}

fn verify_common_metadata(
    metadata: &Metadata,
    owner_uid: u32,
    expected_device: u64,
) -> io::Result<()> {
    if metadata.file_type().is_symlink() {
        return Err(permission_error("Symbolic links are prohibited."));
    }

    if metadata.uid() != owner_uid {
        return Err(permission_error("Materialized source owner differs."));
    }

    if metadata.dev() != expected_device {
        return Err(permission_error(
            "Materialized source crosses a \
             filesystem device boundary.",
        ));
    }

    Ok(())
}

fn verify_directory(metadata: &Metadata, owner_uid: u32, expected_device: u64) -> io::Result<()> {
    verify_common_metadata(metadata, owner_uid, expected_device)?;

    if !metadata.is_dir() {
        return Err(invalid_input("Expected a materialized directory."));
    }

    if metadata.mode() & 0o7777 != SOURCE_DIRECTORY_MODE {
        return Err(permission_error(
            "Materialized directory permissions differ.",
        ));
    }

    Ok(())
}

fn verify_file_metadata(
    metadata: &Metadata,
    expected_length: usize,
    owner_uid: u32,
    expected_device: u64,
) -> io::Result<()> {
    verify_common_metadata(metadata, owner_uid, expected_device)?;

    if !metadata.is_file() {
        return Err(invalid_input("Expected a regular source file."));
    }

    // A regular source file must not be a hard
    // link to another filesystem object.
    if metadata.nlink() != 1 {
        return Err(permission_error("Hard-linked source files are prohibited."));
    }

    if metadata.mode() & 0o7777 != FINAL_FILE_MODE {
        return Err(permission_error("Materialized file permissions differ."));
    }

    if metadata.len() != expected_length as u64 {
        return Err(invalid_input("Materialized source file length differs."));
    }

    Ok(())
}

fn verify_file(
    path: &Path,
    observed: &Metadata,
    expected: &[u8],
    owner_uid: u32,
    expected_device: u64,
) -> io::Result<()> {
    verify_file_metadata(observed, expected.len(), owner_uid, expected_device)?;

    // Refuse final-component symbolic links.
    // NONBLOCK prevents an unexpected FIFO from
    // indefinitely blocking the open operation.
    let descriptor = open(
        path,
        OFlags::RDONLY | OFlags::NOFOLLOW | OFlags::NONBLOCK | OFlags::CLOEXEC,
        Mode::empty(),
    )?;

    let mut file = File::from(descriptor);

    let opened = file.metadata()?;

    verify_same_identity(observed, &opened)?;

    verify_file_metadata(&opened, expected.len(), owner_uid, expected_device)?;

    // Bound the read by the already validated
    // expected file size, plus one byte to
    // detect an unexpected extension.
    let mut contents = Vec::with_capacity(expected.len());

    (&mut file)
        .take(expected.len() as u64 + 1)
        .read_to_end(&mut contents)?;

    if contents.as_slice() != expected {
        return Err(invalid_input("Materialized source file contents differ."));
    }

    // Confirm that the opened object still
    // corresponds to the observed original file.
    let final_metadata = fs::symlink_metadata(path)?;

    verify_same_identity(&opened, &final_metadata)?;

    verify_file_metadata(&final_metadata, expected.len(), owner_uid, expected_device)?;

    Ok(())
}

/// Independently verifies an existing immutable
/// source workspace without materializing or modifying it.
///
/// The original source plan and validated archive
/// must originate from trusted infrastructure.
///
/// Requires exclusive trusted control of the staging
/// root and its ancestors throughout verification.
///
/// This establishes current content and directory
/// identity within this invocation. It does not prove
/// continuity of inode identity across separate
/// provisioning containers.
pub fn verify_existing_source(
    root: &StagingRoot,
    plan: &SourceVolumePlan,
    workspace: &ValidatedWorkspace<'_>,
) -> io::Result<()> {
    verify_existing_source_layout(root,plan,workspace,false)
}

pub fn verify_existing_source_layout(root:&StagingRoot,plan:&SourceVolumePlan,workspace:&ValidatedWorkspace<'_>,market:bool)->io::Result<()>{
    verify_workspace_binding(plan, workspace)?;

    root.verify()?;

    let attempt_path = root
        .path()
        .join(format!("attempt-{}", plan.attempt().attempt_id(),));

    let source_path = root.path().join(plan.subpath());

    if source_path != attempt_path.join("workspace") {
        return Err(invalid_input("Unexpected existing source path."));
    }

    // Establish the current attempt identity.
    let attempt_before = fs::symlink_metadata(&attempt_path)?;

    verify_private_metadata(&attempt_before, root.owner_uid)?;

    let attempt_directory = File::from(open(
        &attempt_path,
        OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
        Mode::empty(),
    )?);

    let attempt_metadata = attempt_directory.metadata()?;

    verify_same_identity(&attempt_before, &attempt_metadata)?;

    verify_private_metadata(&attempt_metadata, root.owner_uid)?;

    let expected_device = root.directory.metadata()?.dev();

    if attempt_metadata.dev() != expected_device {
        return Err(permission_error(
            "Attempt directory crosses a filesystem boundary.",
        ));
    }

    // The attempt directory must contain exactly
    // one workspace and no unexpected siblings.
    let entries=fs::read_dir(&attempt_path)?.map(|e|e.map(|x|x.file_name())).collect::<io::Result<std::collections::BTreeSet<_>>>()?;
    let mut expected=std::collections::BTreeSet::from([std::ffi::OsString::from("workspace")]);
    if market{expected.insert(std::ffi::OsString::from("datasets"));}
    if entries!=expected {
        return Err(invalid_input(
            "Unexpected existing attempt directory layout.",
        ));
    }

    // Pin the current workspace directory.
    let source_before = fs::symlink_metadata(&source_path)?;

    verify_directory(&source_before, root.owner_uid, expected_device)?;

    let source_directory = File::from(open(
        &source_path,
        OFlags::RDONLY | OFlags::DIRECTORY | OFlags::NOFOLLOW | OFlags::CLOEXEC,
        Mode::empty(),
    )?);

    verify_same_identity(&source_before, &source_directory.metadata()?)?;

    // Reuse the same exact content verification
    // that was independently validated in E5.3a.
    verify_workspace_tree(&source_path, workspace, root.owner_uid, expected_device)?;

    // Confirm identities and permissions once more
    // before returning successful verification.
    let source_after = fs::symlink_metadata(&source_path)?;

    verify_same_identity(&source_directory.metadata()?, &source_after)?;

    verify_directory(&source_after, root.owner_uid, expected_device)?;

    let attempt_after = fs::symlink_metadata(&attempt_path)?;

    verify_same_identity(&attempt_directory.metadata()?, &attempt_after)?;

    verify_private_metadata(&attempt_after, root.owner_uid)?;

    root.verify()?;

    Ok(())
}

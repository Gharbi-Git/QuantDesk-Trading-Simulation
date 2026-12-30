#![cfg(target_os = "linux")]

use std::fs::{self, DirBuilder};

use std::io::ErrorKind;

use std::os::unix::fs::{DirBuilderExt, PermissionsExt, symlink};

use std::path::{Path, PathBuf};

use std::sync::atomic::{AtomicU64, Ordering};

use quantdesk_strategy_runner::runtime::docker_source::SourceVolumePlan;

use quantdesk_strategy_runner::runtime::sandbox_lifecycle::AttemptIdentity;

use quantdesk_strategy_runner::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES, RESOURCE_PROFILE_ID,
    STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
};

use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::validated_workspace::{
    ValidatedWorkspace, validate_workspace_paths,
};

use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

use quantdesk_strategy_runner::runtime::workspace_materialization::{
    StagingRoot, stage_verified_source,
};

use serde_json::json;

const ENGINE_ID: &str = "test-engine-001";

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const COMPRESSIBLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

const COMPRESSIBLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

static TEST_SEQUENCE: AtomicU64 = AtomicU64::new(0);

// ---------------------------------------------------------------------
// Trusted test fixtures
// ---------------------------------------------------------------------

struct TestDirectory {
    path: PathBuf,
}

impl TestDirectory {
    fn new() -> Self {
        let temporary_root = fs::canonicalize(std::env::temp_dir()).unwrap();

        let sequence = TEST_SEQUENCE.fetch_add(1, Ordering::Relaxed);

        let path = temporary_root.join(format!(
            "quantdesk-m05-source-provisioning-{}-{sequence}",
            std::process::id(),
        ));

        DirBuilder::new().mode(0o700).create(&path).unwrap();

        fs::set_permissions(&path, fs::Permissions::from_mode(0o700)).unwrap();

        Self { path }
    }

    fn path(&self) -> &Path {
        &self.path
    }
}

impl Drop for TestDirectory {
    fn drop(&mut self) {
        // Test-only disposal of the exclusively
        // allocated temporary fixture.
        //
        // Production handles do not implement
        // automatic recursive deletion.
        let _ = fs::remove_dir_all(&self.path);
    }
}

fn with_workspace<T>(
    archive_bytes: &[u8],
    metadata_bytes: &[u8],
    operation: impl FnOnce(&ValidatedWorkspace<'_>) -> T,
) -> T {
    let metadata = ArchiveMetadata::from_json(metadata_bytes).unwrap();

    let archive = validate_source_archive(archive_bytes, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    operation(&workspace)
}

fn with_portable(operation: impl FnOnce(&ValidatedWorkspace<'_>)) {
    with_workspace(PORTABLE_ARCHIVE, PORTABLE_METADATA, operation);
}

fn source_plan(
    workspace: &ValidatedWorkspace<'_>,
    attempt_id: &str,
    entry_id: &str,
    entry_path: &str,
) -> SourceVolumePlan {
    let approved = ApprovedEnvironment::new(
        EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            digest: format!("sha256:{}", "a".repeat(64),),

            python_version: "3.12.0".to_owned(),
        },
        &format!("sha256:{}", "b".repeat(64),),
    )
    .unwrap();

    let attempt = AttemptIdentity::new("execution-e53", attempt_id, "worker-e53", 1).unwrap();

    let parameters = json!({});

    let specification = SandboxSpecification::new(
        LaunchRequest {
            attempt,

            mode: "SCRIPT",

            source: SourceSelection {
                archive_digest: workspace.digest(),

                entry_point_file_id: entry_id,

                entry_point_path: entry_path,
            },

            environment: approved.identity(),

            resource_profile_id: RESOURCE_PROFILE_ID,

            policy_version: POLICY_VERSION,

            limits: STANDARD_SCRIPT_LIMITS,

            parameters: &parameters,

            datasets: &[],

            required_capabilities: &REQUIRED_CAPABILITIES,
        },
        &approved,
        workspace,
    )
    .unwrap();

    SourceVolumePlan::new(&specification, ENGINE_ID).unwrap()
}

fn portable_plan(workspace: &ValidatedWorkspace<'_>, attempt_id: &str) -> SourceVolumePlan {
    source_plan(workspace, attempt_id, "main", "main.py")
}

fn set_mode(path: &Path, mode: u32) {
    fs::set_permissions(path, fs::Permissions::from_mode(mode)).unwrap();
}

// ---------------------------------------------------------------------
// General source preparation tests
// ---------------------------------------------------------------------

#[test]
fn verifies_complete_portable_workspace() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let plan = source_plan(workspace, "portable", "analysis", "models/analyse_é.py");

        let expected_subpath = plan.subpath().to_owned();

        let mut verified = stage_verified_source(&root, plan, workspace).unwrap();

        assert_eq!(verified.plan().archive_digest(), workspace.digest(),);

        assert_eq!(verified.plan().entry_point_file_id(), "analysis",);

        assert_eq!(verified.plan().entry_point_path(), "models/analyse_é.py",);

        let expected_path = root.path().join(expected_subpath);

        assert_eq!(verified.source_path(), Some(expected_path.as_path()),);

        let source = verified.source_path().unwrap();

        assert_eq!(
            fs::read(source.join("main.py"),).unwrap(),
            workspace.file_bytes("main").unwrap(),
        );

        assert_eq!(
            fs::read(source.join("models/analyse_é.py",),).unwrap(),
            workspace.file_bytes("analysis").unwrap(),
        );

        assert!(fs::read(source.join("empty.py"),).unwrap().is_empty(),);

        assert_eq!(
            fs::read_dir(source.join("models/empty_folder",),)
                .unwrap()
                .count(),
            0,
        );

        verified.verify_contents(workspace).unwrap();

        verified.cleanup().unwrap();

        assert!(verified.is_cleaned(),);
    });
}

#[test]
fn verifies_another_immutable_source_archive() {
    with_workspace(COMPRESSIBLE_ARCHIVE, COMPRESSIBLE_METADATA, |workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let plan = source_plan(workspace, "alternate", "repetitive", "repetitive.py");

        let mut verified = stage_verified_source(&root, plan, workspace).unwrap();

        let contents = fs::read(verified.source_path().unwrap().join("repetitive.py")).unwrap();

        assert_eq!(contents.len(), 128 * 1024,);

        assert!(contents.iter().all(|byte| { *byte == b'x' }),);

        verified.verify_contents(workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

#[test]
fn rejects_archive_substitution_before_allocation() {
    let plan = with_workspace(PORTABLE_ARCHIVE, PORTABLE_METADATA, |workspace| {
        portable_plan(workspace, "substitution")
    });

    with_workspace(COMPRESSIBLE_ARCHIVE, COMPRESSIBLE_METADATA, |workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let error = stage_verified_source(&root, plan, workspace).unwrap_err();

        assert_eq!(error.kind(), ErrorKind::InvalidInput,);

        assert_eq!(fs::read_dir(root.path()).unwrap().count(), 0,);
    });
}

#[test]
fn rejects_duplicate_preparation_without_overwriting() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut original =
            stage_verified_source(&root, portable_plan(workspace, "duplicate"), workspace).unwrap();

        let error = stage_verified_source(&root, portable_plan(workspace, "duplicate"), workspace)
            .unwrap_err();

        assert_eq!(error.kind(), ErrorKind::AlreadyExists,);

        original.verify_contents(workspace).unwrap();

        original.cleanup().unwrap();
    });
}

#[test]
fn rejects_same_length_source_content_mutation() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified =
            stage_verified_source(&root, portable_plan(workspace, "changed-bytes"), workspace)
                .unwrap();

        let file = verified.source_path().unwrap().join("main.py");

        let mut changed = fs::read(&file).unwrap();

        changed[0] ^= 1;

        // Deliberately mutate trusted test
        // resources while preserving the
        // original file length and final mode.
        set_mode(&file, 0o600);

        fs::write(&file, changed).unwrap();

        set_mode(&file, 0o444);

        assert!(verified.verify_contents(workspace).is_err(),);

        // Restore the original trusted fixture.
        set_mode(&file, 0o600);

        fs::write(&file, workspace.file_bytes("main").unwrap()).unwrap();

        set_mode(&file, 0o444);

        verified.verify_contents(workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

#[test]
fn rejects_unexpected_and_missing_source_entries() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified =
            stage_verified_source(&root, portable_plan(workspace, "tree-mismatch"), workspace)
                .unwrap();

        let source = verified.source_path().unwrap();

        let unexpected = source.join("unexpected.py");

        fs::write(&unexpected, b"print('unexpected')").unwrap();

        set_mode(&unexpected, 0o444);

        assert!(verified.verify_contents(workspace).is_err(),);

        fs::remove_file(&unexpected).unwrap();

        verified.verify_contents(workspace).unwrap();

        // Removing an empty directory must
        // also invalidate the entire source.
        let empty_directory = source.join("models/empty_folder");

        fs::remove_dir(&empty_directory).unwrap();

        assert!(verified.verify_contents(workspace).is_err(),);

        fs::create_dir(&empty_directory).unwrap();

        set_mode(&empty_directory, 0o755);

        verified.verify_contents(workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

#[test]
fn rejects_symbolic_link_substitution() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified =
            stage_verified_source(&root, portable_plan(workspace, "symbolic-link"), workspace)
                .unwrap();

        let source = verified.source_path().unwrap();

        let original = source.join("main.py");

        let external = root.path().join("external.py");

        // Even a symbolic link to identical
        // contents must be rejected.
        fs::write(&external, workspace.file_bytes("main").unwrap()).unwrap();

        set_mode(&external, 0o444);

        fs::remove_file(&original).unwrap();

        symlink(&external, &original).unwrap();

        assert!(verified.verify_contents(workspace).is_err(),);

        verified.cleanup().unwrap();

        assert!(external.is_file(),);
    });
}

#[test]
fn rejects_hard_link_substitution() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified =
            stage_verified_source(&root, portable_plan(workspace, "hard-link"), workspace).unwrap();

        let source = verified.source_path().unwrap();

        let original = source.join("main.py");

        let external = root.path().join("external.py");

        fs::write(&external, workspace.file_bytes("main").unwrap()).unwrap();

        set_mode(&external, 0o444);

        fs::remove_file(&original).unwrap();

        fs::hard_link(&external, &original).unwrap();

        assert!(verified.verify_contents(workspace).is_err(),);

        verified.cleanup().unwrap();

        assert!(external.is_file(),);
    });
}

#[test]
fn rejects_unexpected_file_and_directory_permissions() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified =
            stage_verified_source(&root, portable_plan(workspace, "permissions"), workspace)
                .unwrap();

        let source = verified.source_path().unwrap();

        let file = source.join("main.py");

        set_mode(&file, 0o644);

        assert!(verified.verify_contents(workspace).is_err(),);

        set_mode(&file, 0o444);

        verified.verify_contents(workspace).unwrap();

        let folder = source.join("models");

        set_mode(&folder, 0o777);

        assert!(verified.verify_contents(workspace).is_err(),);

        set_mode(&folder, 0o755);

        verified.verify_contents(workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

#[test]
fn rejects_replaced_original_workspace_directory() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified = stage_verified_source(
            &root,
            portable_plan(workspace, "replaced-directory"),
            workspace,
        )
        .unwrap();

        let original = verified.source_path().unwrap().to_path_buf();

        let relocated = verified.attempt_path().join("original-workspace");

        fs::rename(&original, &relocated).unwrap();

        fs::create_dir(&original).unwrap();

        set_mode(&original, 0o755);

        assert!(verified.verify_contents(workspace).is_err(),);

        // Restore original fixture identity.
        fs::remove_dir(&original).unwrap();

        fs::rename(&relocated, &original).unwrap();

        verified.verify_contents(workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

#[test]
fn rejects_verification_after_explicit_cleanup() {
    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified =
            stage_verified_source(&root, portable_plan(workspace, "cleaned"), workspace).unwrap();

        let original = verified.attempt_path().to_path_buf();

        verified.cleanup().unwrap();

        assert!(verified.is_cleaned(),);

        assert!(verified.source_path().is_none(),);

        assert!(!original.exists(),);

        assert!(verified.verify_contents(workspace).is_err(),);

        // Existing successful cleanup remains
        // idempotent.
        verified.cleanup().unwrap();
    });
}

#[test]
fn independently_verifies_existing_source_tree() {
    use quantdesk_strategy_runner::runtime::workspace_materialization::verify_existing_source;

    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified = stage_verified_source(
            &root,
            portable_plan(workspace, "independent-verification"),
            workspace,
        )
        .unwrap();

        // Independent verification does not receive
        // the original materialization directory handles.
        verify_existing_source(&root, verified.plan(), workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

#[test]
fn independent_verifier_rejects_same_length_mutation() {
    use quantdesk_strategy_runner::runtime::workspace_materialization::verify_existing_source;

    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified = stage_verified_source(
            &root,
            portable_plan(workspace, "independent-byte-check"),
            workspace,
        )
        .unwrap();

        let path = verified.source_path().unwrap().join("main.py");

        let original = fs::read(&path).unwrap();

        let mut modified = original.clone();

        modified[0] ^= 1;

        set_mode(&path, 0o600);

        fs::write(&path, modified).unwrap();

        set_mode(&path, 0o444);

        assert!(verify_existing_source(&root, verified.plan(), workspace,).is_err(),);

        // Restore the controlled acceptance fixture.
        set_mode(&path, 0o600);

        fs::write(&path, original).unwrap();

        set_mode(&path, 0o444);

        verify_existing_source(&root, verified.plan(), workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

#[test]
fn independent_verifier_rejects_unexpected_attempt_entries() {
    use quantdesk_strategy_runner::runtime::workspace_materialization::verify_existing_source;

    with_portable(|workspace| {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let mut verified = stage_verified_source(
            &root,
            portable_plan(workspace, "independent-layout"),
            workspace,
        )
        .unwrap();

        let unexpected = verified.attempt_path().join("unexpected");

        fs::create_dir(&unexpected).unwrap();

        assert!(verify_existing_source(&root, verified.plan(), workspace,).is_err(),);

        fs::remove_dir(&unexpected).unwrap();

        verify_existing_source(&root, verified.plan(), workspace).unwrap();

        verified.cleanup().unwrap();
    });
}

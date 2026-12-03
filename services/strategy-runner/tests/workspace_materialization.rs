#![cfg(target_os = "linux")]

use std::fs::{self, DirBuilder};
use std::io::ErrorKind;
use std::os::unix::fs::{DirBuilderExt, MetadataExt, PermissionsExt, symlink};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicU64, Ordering};

use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

use quantdesk_strategy_runner::runtime::workspace_materialization::{StagedWorkspace, StagingRoot};

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const COMPRESSIBLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

const COMPRESSIBLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

static TEST_SEQUENCE: AtomicU64 = AtomicU64::new(0);

struct TestDirectory {
    path: PathBuf,
}

impl TestDirectory {
    fn new() -> Self {
        let temporary_root = fs::canonicalize(std::env::temp_dir()).unwrap();

        let sequence = TEST_SEQUENCE.fetch_add(1, Ordering::Relaxed);

        let path = temporary_root.join(format!(
            "quantdesk-m05-materialization-{}-{sequence}",
            std::process::id()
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
        // Test-only emergency cleanup.
        // Production staging handles deliberately
        // do not perform automatic cleanup.
        let _ = fs::remove_dir_all(&self.path);
    }
}

fn stage_portable<'a>(root: &'a StagingRoot, attempt_id: &str) -> StagedWorkspace<'a> {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    root.stage(attempt_id, &workspace, "main", "main.py")
        .unwrap()
}

fn mode(path: &Path) -> u32 {
    fs::symlink_metadata(path).unwrap().mode() & 0o7777
}

#[test]
fn opens_private_staging_root() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    assert_eq!(root.path(), temporary.path());

    assert_eq!(mode(root.path()), 0o700);
}

#[test]
fn rejects_non_private_staging_root() {
    let temporary = TestDirectory::new();

    fs::set_permissions(temporary.path(), fs::Permissions::from_mode(0o755)).unwrap();

    let error = StagingRoot::open(temporary.path()).unwrap_err();

    assert_eq!(error.kind(), ErrorKind::PermissionDenied);
}

#[test]
fn rejects_relative_staging_root() {
    let error = StagingRoot::open(Path::new("relative/staging")).unwrap_err();

    assert_eq!(error.kind(), ErrorKind::InvalidInput);
}

#[test]
fn rejects_symbolic_link_staging_root() {
    let temporary = TestDirectory::new();
    let target = TestDirectory::new();

    let alias = temporary.path().join("alias");

    symlink(target.path(), &alias).unwrap();

    assert!(StagingRoot::open(&alias).is_err());
}

#[test]
fn materializes_portable_workspace() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut staged = stage_portable(&root, "portable");

    let source = staged.source_path().unwrap();

    assert_eq!(
        fs::read(source.join("main.py")).unwrap(),
        b"print('QuantDesk')\n"
    );

    assert_eq!(
        fs::read(source.join("requirements.txt")).unwrap(),
        b"numpy\n"
    );

    assert!(fs::read(source.join("empty.py")).unwrap().is_empty());

    assert!(source.join("models").is_dir());

    assert!(source.join("models/empty_folder").is_dir());

    assert_eq!(
        fs::read_dir(source.join("models/empty_folder"))
            .unwrap()
            .count(),
        0
    );

    assert!(!source.join("manifest.json").exists());

    assert!(!source.join("source").exists());

    assert_eq!(staged.entry_point(), "main.py");

    assert_eq!(staged.attempt_id(), "portable");

    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    assert_eq!(staged.source_digest(), metadata.digest);

    staged.cleanup().unwrap();
}

#[test]
fn preserves_unicode_and_original_line_endings() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut staged = stage_portable(&root, "unicode");

    let source = staged.source_path().unwrap();

    let expected = concat!(
        "# Analyse financi\u{00e8}re ",
        "\u{2014} \u{0394}, \u{03c3}, ",
        "\u{20ac}\r\n",
        "message = '\u{4f60}\u{597d}'\r\n"
    );

    assert_eq!(
        fs::read(source.join("models/analyse_é.py")).unwrap(),
        expected.as_bytes()
    );

    staged.cleanup().unwrap();
}

#[test]
fn applies_expected_linux_permissions() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut staged = stage_portable(&root, "permissions");

    let source = staged.source_path().unwrap();

    assert_eq!(mode(staged.attempt_path()), 0o700);

    assert_eq!(mode(source), 0o755);

    assert_eq!(mode(&source.join("models")), 0o755);

    assert_eq!(mode(&source.join("main.py")), 0o444);

    assert_eq!(mode(&source.join("empty.py")), 0o444);

    assert_eq!(mode(&source.join("models/analyse_é.py")), 0o444);

    // The test executes under a non-root Linux UID.
    // Ordinary writes to the read-only file must fail.
    let error = fs::write(source.join("main.py"), b"unexpected mutation").unwrap_err();

    assert_eq!(error.kind(), ErrorKind::PermissionDenied);

    staged.cleanup().unwrap();
}

#[test]
fn isolates_distinct_attempt_directories() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut first = stage_portable(&root, "first");

    let mut second = stage_portable(&root, "second");

    assert_ne!(first.attempt_path(), second.attempt_path());

    assert_ne!(
        fs::metadata(first.source_path().unwrap()).unwrap().ino(),
        fs::metadata(second.source_path().unwrap()).unwrap().ino()
    );

    first.cleanup().unwrap();

    assert!(second.source_path().unwrap().join("main.py").is_file());

    second.cleanup().unwrap();
}

#[test]
fn rejects_duplicate_attempt_without_overwriting() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut first = stage_portable(&root, "duplicate");

    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    let error = root
        .stage("duplicate", &workspace, "main", "main.py")
        .unwrap_err();

    assert_eq!(error.kind(), ErrorKind::AlreadyExists);

    assert_eq!(
        fs::read(first.source_path().unwrap().join("main.py")).unwrap(),
        b"print('QuantDesk')\n"
    );

    first.cleanup().unwrap();
}

#[test]
fn rejects_invalid_attempt_identity_before_writing() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    for attempt_id in ["../escape", "nested/attempt", "nested\\attempt", ""] {
        assert!(
            root.stage(attempt_id, &workspace, "main", "main.py",)
                .is_err()
        );
    }

    assert_eq!(fs::read_dir(root.path()).unwrap().count(), 0);
}

#[test]
fn rejects_entry_point_mismatch_before_writing() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    let error = root
        .stage("mismatch", &workspace, "main", "empty.py")
        .unwrap_err();

    assert_eq!(error.kind(), ErrorKind::InvalidInput);

    assert_eq!(fs::read_dir(root.path()).unwrap().count(), 0);
}

#[test]
fn cleanup_is_idempotent_after_success() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut staged = stage_portable(&root, "cleanup");

    let attempt_path = staged.attempt_path().to_owned();

    staged.cleanup().unwrap();

    assert!(staged.is_cleaned());

    assert!(staged.source_path().is_none());

    assert!(!attempt_path.exists());

    staged.cleanup().unwrap();

    assert!(fs::read_dir(root.path()).unwrap().next().is_none());
}

#[test]
fn cleanup_rejects_replaced_attempt_directory() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut staged = stage_portable(&root, "replacement");

    let original = staged.attempt_path().to_owned();

    let relocated = root.path().join("relocated-original");

    fs::rename(&original, &relocated).unwrap();

    DirBuilder::new().mode(0o700).create(&original).unwrap();

    fs::write(original.join("sentinel"), b"preserve").unwrap();

    assert!(staged.cleanup().is_err());

    assert!(!staged.is_cleaned());

    assert_eq!(fs::read(original.join("sentinel")).unwrap(), b"preserve");

    // Trusted reconciliation for this test.
    fs::remove_dir_all(&original).unwrap();

    fs::rename(&relocated, &original).unwrap();

    staged.cleanup().unwrap();
}

#[test]
fn cleanup_does_not_follow_symbolic_links() {
    let temporary = TestDirectory::new();
    let external = TestDirectory::new();

    fs::write(external.path().join("sentinel"), b"outside workspace").unwrap();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let mut staged = stage_portable(&root, "symlink-cleanup");

    symlink(
        external.path(),
        staged.source_path().unwrap().join("unexpected-link"),
    )
    .unwrap();

    staged.cleanup().unwrap();

    assert_eq!(
        fs::read(external.path().join("sentinel")).unwrap(),
        b"outside workspace"
    );
}

#[test]
fn materializes_compressible_reference_archive() {
    let temporary = TestDirectory::new();

    let root = StagingRoot::open(temporary.path()).unwrap();

    let metadata = ArchiveMetadata::from_json(COMPRESSIBLE_METADATA).unwrap();

    let archive = validate_source_archive(COMPRESSIBLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    let entry = workspace.entries().next().unwrap();

    let mut staged = root
        .stage("compressible", &workspace, entry.id(), "repetitive.py")
        .unwrap();

    let content = fs::read(staged.source_path().unwrap().join("repetitive.py")).unwrap();

    assert_eq!(content.len(), 128 * 1024);

    assert!(content.iter().all(|byte| *byte == b'x'));

    staged.cleanup().unwrap();
}

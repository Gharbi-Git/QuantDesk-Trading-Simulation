//! M05 Phase 6.3F source materialization acceptance.
//!
//! These tests strengthen the existing validation and
//! staging pipeline without exposing arbitrary execution.
//!
//! The storage exhaustion scenario requires a dedicated
//! small Linux tmpfs and is executed separately.

use quantdesk_strategy_runner::runtime::unicode_case_folding::fold;

use quantdesk_strategy_runner::runtime::workspace_paths::{validate_name, validate_relative_path};

const CASE_FOLDING_TABLE: &str = include_str!(concat!(
    env!("CARGO_MANIFEST_DIR"),
    "/../../apps/api/src/QuantDesk.Modules/",
    "StrategyRegistry/Domain/Rules/Unicode/",
    "CaseFolding-16.0.0.txt"
));

fn parse_scalar(value: &str) -> char {
    let code_point = u32::from_str_radix(value.trim(), 16).unwrap();

    char::from_u32(code_point).unwrap()
}

#[test]
fn verifies_every_authoritative_unicode_mapping() {
    let mut verified = 0usize;

    for line in CASE_FOLDING_TABLE.lines() {
        let data = line.split('#').next().unwrap_or_default().trim();

        if data.is_empty() {
            continue;
        }

        let fields: Vec<&str> = data.split(';').map(str::trim).collect();

        if !matches!(fields[1], "C" | "F") {
            continue;
        }

        let source = parse_scalar(fields[0]).to_string();

        let expected: String = fields[2].split_whitespace().map(parse_scalar).collect();

        assert_eq!(
            fold(&source),
            expected,
            "Unicode mapping mismatch for {}",
            fields[0]
        );

        verified += 1;
    }

    assert_eq!(verified, 1557);
}

#[test]
fn verifies_portable_unicode_path_boundaries() {
    // Supplementary Unicode characters occupy four
    // UTF-8 bytes and two UTF-16 code units.

    let exact_segment = "😀".repeat(32);
    let oversized_segment = "😀".repeat(33);

    assert_eq!(exact_segment.len(), 128);

    assert!(validate_name(&exact_segment).is_ok());

    assert!(validate_name(&oversized_segment).is_err());

    let exact_path = [
        "a".repeat(120),
        "b".repeat(120),
        "c".repeat(120),
        "d".repeat(120),
        "e".repeat(28),
    ]
    .join("/");

    assert_eq!(exact_path.len(), 512);

    assert!(validate_relative_path(&exact_path).is_ok());

    assert!(validate_relative_path(&format!("{exact_path}f")).is_err());

    assert!(validate_name("research model.py").is_ok());

    assert!(validate_name("research\u{00A0}").is_err());

    assert!(validate_name("research_e\u{0301}.py").is_err());

    assert!(validate_name("research_é.py").is_ok());
}

#[cfg(target_os = "linux")]
mod linux {
    use std::fs::{self, DirBuilder};
    use std::io::{self, ErrorKind};
    use std::os::unix::fs::{DirBuilderExt, PermissionsExt, symlink};
    use std::path::{Path, PathBuf};
    use std::sync::atomic::{AtomicU64, Ordering};

    use quantdesk_strategy_runner::runtime::source_archive::{
        ArchiveMetadata, validate_source_archive,
    };

    use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

    use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

    use quantdesk_strategy_runner::runtime::workspace_materialization::{
        StagedWorkspace, StagingRoot,
    };

    const PORTABLE_ARCHIVE: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

    const PORTABLE_METADATA: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

    const COMPRESSIBLE_ARCHIVE: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

    const COMPRESSIBLE_METADATA: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

    static SEQUENCE: AtomicU64 = AtomicU64::new(0);

    struct TestDirectory {
        path: PathBuf,
    }

    impl TestDirectory {
        fn new() -> Self {
            Self::under(&std::env::temp_dir())
        }

        fn under(parent: &Path) -> Self {
            let parent = fs::canonicalize(parent).unwrap();

            let sequence = SEQUENCE.fetch_add(1, Ordering::Relaxed);

            let path = parent.join(format!(
                "quantdesk-m05-acceptance-{}-{sequence}",
                std::process::id()
            ));

            create_private_directory(&path);

            Self { path }
        }

        fn path(&self) -> &Path {
            &self.path
        }
    }

    impl Drop for TestDirectory {
        fn drop(&mut self) {
            // Test-only emergency cleanup.
            let _ = fs::remove_dir_all(&self.path);
        }
    }

    fn create_private_directory(path: &Path) {
        DirBuilder::new().mode(0o700).create(path).unwrap();

        fs::set_permissions(path, fs::Permissions::from_mode(0o700)).unwrap();
    }

    fn stage_portable<'a>(
        root: &'a StagingRoot,
        attempt_id: &str,
        entry_point_id: &str,
        entry_point_path: &str,
    ) -> io::Result<StagedWorkspace<'a>> {
        let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

        let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        let workspace = validate_workspace_paths(&hierarchy).unwrap();

        root.stage(attempt_id, &workspace, entry_point_id, entry_point_path)
    }

    fn assert_empty_directory(path: &Path) {
        assert_eq!(
            fs::read_dir(path).unwrap().count(),
            0,
            "Unexpected remaining files in {}",
            path.display()
        );
    }

    #[test]
    fn rejects_replaced_staging_root_before_writing() {
        let temporary = TestDirectory::new();

        let original = temporary.path().join("staging");

        let relocated = temporary.path().join("original-staging");

        create_private_directory(&original);

        let root = StagingRoot::open(&original).unwrap();

        fs::rename(&original, &relocated).unwrap();

        create_private_directory(&original);

        fs::write(original.join("sentinel"), b"replacement directory").unwrap();

        let error = stage_portable(&root, "replacement", "main", "main.py").unwrap_err();

        assert_eq!(error.kind(), ErrorKind::PermissionDenied);

        assert_eq!(
            fs::read(original.join("sentinel")).unwrap(),
            b"replacement directory"
        );

        assert!(!original.join("attempt-replacement").exists());

        assert_empty_directory(&relocated);
    }

    #[test]
    fn rejects_staging_root_permission_changes() {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        fs::set_permissions(temporary.path(), fs::Permissions::from_mode(0o755)).unwrap();

        let error = stage_portable(&root, "permission-change", "main", "main.py").unwrap_err();

        assert_eq!(error.kind(), ErrorKind::PermissionDenied);

        assert_empty_directory(temporary.path());

        fs::set_permissions(temporary.path(), fs::Permissions::from_mode(0o700)).unwrap();

        // A valid attempt must still work after
        // the trusted root permissions are restored.

        let mut staged =
            stage_portable(&root, "after-permission-repair", "main", "main.py").unwrap();

        staged.cleanup().unwrap();

        assert_empty_directory(temporary.path());
    }

    #[test]
    fn rejects_existing_attempt_symbolic_link() {
        let temporary = TestDirectory::new();
        let external = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let sentinel = external.path().join("sentinel");

        fs::write(&sentinel, b"external source").unwrap();

        let alias = root.path().join("attempt-existing");

        symlink(external.path(), &alias).unwrap();

        let error = stage_portable(&root, "existing", "main", "main.py").unwrap_err();

        assert_eq!(error.kind(), ErrorKind::AlreadyExists);

        assert!(
            fs::symlink_metadata(&alias)
                .unwrap()
                .file_type()
                .is_symlink()
        );

        assert_eq!(fs::read(&sentinel).unwrap(), b"external source");

        assert!(!external.path().join("workspace").exists());
    }

    #[test]
    fn materializes_nested_authorized_entry_point() {
        let temporary = TestDirectory::new();

        let root = StagingRoot::open(temporary.path()).unwrap();

        let expected = "models/analyse_é.py";

        let mut staged = stage_portable(&root, "nested-entry-point", "analysis", expected).unwrap();

        assert_eq!(staged.entry_point(), expected);

        let source_path = staged.source_path().unwrap();

        let entry_point = source_path.join(expected);

        assert!(entry_point.is_file());

        let expected_content = concat!(
            "# Analyse financi\u{00e8}re ",
            "\u{2014} \u{0394}, \u{03c3}, ",
            "\u{20ac}\r\n",
            "message = '\u{4f60}\u{597d}'\r\n"
        );

        assert_eq!(fs::read(&entry_point).unwrap(), expected_content.as_bytes());

        staged.cleanup().unwrap();

        assert_empty_directory(temporary.path());
    }

    fn verify_fault_test_mount() {
        let mount_information = fs::read_to_string("/proc/self/mountinfo").unwrap();

        let dedicated_tmpfs = mount_information.lines().any(|line| {
            let Some((left, right)) = line.split_once(" - ") else {
                return false;
            };

            left.split_whitespace().nth(4) == Some("/m05-fault")
                && right.split_whitespace().next() == Some("tmpfs")
        });

        assert!(dedicated_tmpfs, "A dedicated /m05-fault tmpfs is required.");
    }

    #[test]
    #[ignore = "requires dedicated 64 KiB Linux tmpfs"]
    fn storage_exhaustion_rolls_back_partial_workspace() {
        verify_fault_test_mount();

        let temporary = TestDirectory::under(Path::new("/m05-fault"));

        let root = StagingRoot::open(temporary.path()).unwrap();

        let metadata = ArchiveMetadata::from_json(COMPRESSIBLE_METADATA).unwrap();

        let archive = validate_source_archive(COMPRESSIBLE_ARCHIVE, &metadata).unwrap();

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        let workspace = validate_workspace_paths(&hierarchy).unwrap();

        let entry = workspace.entries().next().unwrap();

        assert_eq!(workspace.file_bytes(entry.id()).unwrap().len(), 128 * 1024);

        // The source requires 128 KiB, but the
        // dedicated filesystem permits only 64 KiB.
        //
        // Source validation succeeds. Physical
        // materialization must fail.

        let error = root
            .stage(
                "storage-exhaustion",
                &workspace,
                entry.id(),
                "repetitive.py",
            )
            .unwrap_err();

        assert_eq!(
            error.kind(),
            ErrorKind::StorageFull,
            "Expected actual filesystem exhaustion: {error}"
        );

        println!("PASS real Linux storage exhaustion observed");

        assert!(!root.path().join("attempt-storage-exhaustion").exists());

        assert_empty_directory(root.path());

        println!("PASS partial source workspace removed");

        // Ensure that failure did not leave the
        // staging root unusable.

        let mut recovered = stage_portable(&root, "recovery", "main", "main.py").unwrap();

        assert_eq!(
            fs::read(recovered.source_path().unwrap().join("main.py")).unwrap(),
            b"print('QuantDesk')\n"
        );

        println!("PASS subsequent valid workspace staged");

        recovered.cleanup().unwrap();

        assert_empty_directory(root.path());

        println!("PASS final staging root is empty");

        println!("M05_STORAGE_FAULT_ACCEPTANCE_OK");
    }
}

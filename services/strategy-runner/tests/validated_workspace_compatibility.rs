use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, BinaryValidatedArchive, compute_archive_digest, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::validated_workspace::{
    WorkspaceValidationResult, validate_workspace_paths,
};

use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

use serde_json::{Value, json};

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const COMPRESSIBLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

const COMPRESSIBLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

fn portable_archive() -> BinaryValidatedArchive {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap()
}

#[test]
fn validates_complete_m03_portable_workspace() {
    let archive = portable_archive();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(workspace.node_count(), 6);

    assert_eq!(workspace.digest(), archive.digest());

    assert_eq!(workspace.path("main"), Some("main.py"));

    assert_eq!(workspace.path("models"), Some("models"));

    assert_eq!(workspace.path("analysis"), Some("models/analyse_é.py"));

    assert_eq!(workspace.path("empty-folder"), Some("models/empty_folder"));
}

#[test]
fn preserves_exact_source_file_content() {
    let archive = portable_archive();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(
        workspace.file_bytes("main"),
        Some(b"print('QuantDesk')\n".as_slice())
    );

    assert_eq!(workspace.file_bytes("empty-file"), Some(b"".as_slice()));

    assert_eq!(
        workspace.file_bytes("requirements"),
        Some(b"numpy\n".as_slice())
    );

    assert_eq!(workspace.file_bytes("models"), None);

    assert_eq!(workspace.file_bytes("missing"), None);
}

#[test]
fn resolves_root_python_entry_point() {
    let archive = portable_archive();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(
        workspace.resolve_python_entry_point("main").unwrap(),
        "main.py"
    );
}

#[test]
fn resolves_nested_unicode_python_entry_point() {
    let archive = portable_archive();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(
        workspace
            .verify_python_entry_point("analysis", "models/analyse_é.py",)
            .unwrap(),
        "models/analyse_é.py"
    );
}

#[test]
fn rejects_folder_and_non_python_entry_points() {
    let archive = portable_archive();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    for id in [
        "models",
        "empty-folder",
        "requirements",
        "missing",
        "MAIN",
        "../main",
    ] {
        assert!(workspace.resolve_python_entry_point(id).is_err());
    }
}

#[test]
fn rejects_entry_point_identity_path_mismatch() {
    let archive = portable_archive();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    for path in [
        "empty.py",
        "MAIN.py",
        "models/analyse_é.py",
        "../main.py",
        "/main.py",
    ] {
        assert!(workspace.verify_python_entry_point("main", path).is_err());
    }
}

#[test]
fn supports_compressible_source_workspace() {
    let metadata = ArchiveMetadata::from_json(COMPRESSIBLE_METADATA).unwrap();

    let archive = validate_source_archive(COMPRESSIBLE_ARCHIVE, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    let entry = workspace.entries().next().unwrap();

    assert_eq!(entry.relative_path(), "repetitive.py");

    assert_eq!(workspace.file_bytes(entry.id()).unwrap().len(), 128 * 1024);
}

// Test-only builder for small, strictly stored ZIP archives.
//
// This allows logical workspace rejection tests to pass
// the binary integrity layer before reaching path validation.

fn push_u16(bytes: &mut Vec<u8>, value: u16) {
    bytes.extend_from_slice(&value.to_le_bytes());
}

fn push_u32(bytes: &mut Vec<u8>, value: u32) {
    bytes.extend_from_slice(&value.to_le_bytes());
}

fn stored_zip(entries: &[(&str, &[u8])]) -> Vec<u8> {
    let mut local = Vec::new();
    let mut central = Vec::new();

    for (name, content) in entries {
        let offset = local.len() as u32;

        let name_bytes = name.as_bytes();
        let name_size = name_bytes.len() as u16;
        let size = content.len() as u32;

        let crc = crc32fast::hash(content);

        // Local file header.

        push_u32(&mut local, 0x04034B50);
        push_u16(&mut local, 20);
        push_u16(&mut local, 0x0800);
        push_u16(&mut local, 0);
        push_u32(&mut local, 0);
        push_u32(&mut local, crc);
        push_u32(&mut local, size);
        push_u32(&mut local, size);
        push_u16(&mut local, name_size);
        push_u16(&mut local, 0);

        local.extend_from_slice(name_bytes);
        local.extend_from_slice(content);

        // Central directory header.

        push_u32(&mut central, 0x02014B50);
        push_u16(&mut central, 20);
        push_u16(&mut central, 20);
        push_u16(&mut central, 0x0800);
        push_u16(&mut central, 0);
        push_u32(&mut central, 0);
        push_u32(&mut central, crc);
        push_u32(&mut central, size);
        push_u32(&mut central, size);
        push_u16(&mut central, name_size);
        push_u16(&mut central, 0);
        push_u16(&mut central, 0);
        push_u16(&mut central, 0);
        push_u16(&mut central, 0);
        push_u32(&mut central, 0);
        push_u32(&mut central, offset);

        central.extend_from_slice(name_bytes);
    }

    let central_offset = local.len() as u32;
    let central_size = central.len() as u32;

    local.extend_from_slice(&central);

    // End of central directory.

    push_u32(&mut local, 0x06054B50);
    push_u16(&mut local, 0);
    push_u16(&mut local, 0);
    push_u16(&mut local, entries.len() as u16);
    push_u16(&mut local, entries.len() as u16);
    push_u32(&mut local, central_size);
    push_u32(&mut local, central_offset);
    push_u16(&mut local, 0);

    local
}

fn node(id: &str, parent_id: Option<&str>, name: &str, kind: &str) -> Value {
    json!({
        "id": id,
        "parentId": parent_id,
        "name": name,
        "kind": kind,
    })
}

fn fixture(nodes: Vec<Value>, source_entries: &[(&str, &[u8])]) -> BinaryValidatedArchive {
    let manifest = serde_json::to_vec(&json!({
        "formatVersion": "1.0",
        "nodes": nodes,
    }))
    .unwrap();

    let mut entries = vec![("manifest.json", manifest.as_slice())];

    entries.extend_from_slice(source_entries);

    let bytes = stored_zip(&entries);

    let metadata = ArchiveMetadata {
        format_version: "1.0".to_owned(),
        digest: compute_archive_digest(&bytes),
        compressed_size_bytes: bytes.len(),
        uncompressed_size_bytes: entries.iter().map(|(_, content)| content.len()).sum(),
        entry_count: entries.len(),
    };

    validate_source_archive(&bytes, &metadata).expect("Test fixture must pass binary validation.")
}

fn validate_fixture(archive: &BinaryValidatedArchive) -> WorkspaceValidationResult<()> {
    let hierarchy = validate_workspace_hierarchy(archive)
        .expect("Test fixture must pass hierarchy validation.");

    validate_workspace_paths(&hierarchy)?;

    Ok(())
}

#[test]
fn accepts_valid_uppercase_python_entry_point() {
    let archive = fixture(
        vec![node("main", None, "MAIN.PY", "file")],
        &[("source/MAIN.PY", b"print(1)")],
    );

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(
        workspace.resolve_python_entry_point("main").unwrap(),
        "MAIN.PY"
    );
}

#[test]
fn rejects_manifest_traversal_name() {
    let archive = fixture(
        vec![node("main", None, "../main.py", "file")],
        &[("source/../main.py", b"print(1)")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_reserved_filename() {
    let archive = fixture(
        vec![node("main", None, "CON.py", "file")],
        &[("source/CON.py", b"print(1)")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_non_nfc_filename() {
    let archive = fixture(
        vec![node("main", None, "e\u{0301}.py", "file")],
        &[("source/e\u{0301}.py", b"print(1)")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_ascii_case_collision() {
    let archive = fixture(
        vec![
            node("a", None, "main.py", "file"),
            node("b", None, "MAIN.py", "file"),
        ],
        &[
            ("source/main.py", b"print(1)"),
            ("source/MAIN.py", b"print(2)"),
        ],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_unicode_case_folding_collision() {
    let archive = fixture(
        vec![
            node("a", None, "Straße.py", "file"),
            node("b", None, "STRASSE.py", "file"),
        ],
        &[
            ("source/Straße.py", b"print(1)"),
            ("source/STRASSE.py", b"print(2)"),
        ],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_file_folder_name_collision() {
    let archive = fixture(
        vec![
            node("a", None, "models", "folder"),
            node("b", None, "MODELS", "file"),
        ],
        &[("source/models/", b""), ("source/MODELS", b"content")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_manifest_archive_filename_mismatch() {
    let archive = fixture(
        vec![node("main", None, "main.py", "file")],
        &[("source/other.py", b"print(1)")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_manifest_archive_case_mismatch() {
    let archive = fixture(
        vec![node("main", None, "main.py", "file")],
        &[("source/MAIN.py", b"print(1)")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_folder_without_directory_entry() {
    let archive = fixture(
        vec![node("models", None, "models", "folder")],
        &[("source/models", b"")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn rejects_file_represented_as_directory() {
    let archive = fixture(
        vec![node("main", None, "main.py", "file")],
        &[("source/main.py/", b"")],
    );

    assert!(validate_fixture(&archive).is_err());
}

#[test]
fn accepts_empty_workspace() {
    let archive = fixture(vec![], &[]);

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(workspace.node_count(), 0);

    assert!(workspace.resolve_python_entry_point("main").is_err());
}

use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::workspace_manifest::{
    WorkspaceNodeKind, validate_workspace_hierarchy,
};

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const COMPRESSIBLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

const COMPRESSIBLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

#[test]
fn validates_m03_portable_workspace() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    assert_eq!(workspace.node_count(), 6);
    assert_eq!(workspace.file_count(), 4);
    assert_eq!(workspace.folder_count(), 2);

    assert_eq!(workspace.archive().digest(), metadata.digest);
}

#[test]
fn preserves_root_python_file_identity() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    let main = workspace.node("main").unwrap();

    assert_eq!(main.id(), "main");
    assert_eq!(main.name(), "main.py");
    assert_eq!(main.parent_id(), None);
    assert_eq!(main.kind(), WorkspaceNodeKind::File);

    assert!(main.is_file());
    assert!(!main.is_folder());
}

#[test]
fn preserves_nested_unicode_filename() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    let analysis = workspace.node("analysis").unwrap();

    assert_eq!(analysis.parent_id(), Some("models"));

    assert_eq!(analysis.name(), "analyse_\u{00e9}.py");

    assert!(analysis.is_file());
}

#[test]
fn preserves_empty_folder() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    let folder = workspace.node("empty-folder").unwrap();

    assert_eq!(folder.name(), "empty_folder");

    assert_eq!(folder.parent_id(), Some("models"));

    assert!(folder.is_folder());

    assert_eq!(workspace.children("empty-folder").count(), 0);
}

#[test]
fn preserves_empty_file() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    let empty = workspace.node("empty-file").unwrap();

    assert_eq!(empty.name(), "empty.py");
    assert!(empty.is_file());

    assert_eq!(
        workspace.archive().entry("source/empty.py"),
        Some(b"".as_slice())
    );
}

#[test]
fn resolves_root_nodes() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    let mut root_ids: Vec<&str> = workspace.root_nodes().map(|node| node.id()).collect();

    root_ids.sort_unstable();

    assert_eq!(
        root_ids,
        vec!["empty-file", "main", "models", "requirements"]
    );
}

#[test]
fn resolves_folder_children() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    let mut children: Vec<&str> = workspace.children("models").map(|node| node.id()).collect();

    children.sort_unstable();

    assert_eq!(children, vec!["analysis", "empty-folder"]);
}

#[test]
fn unknown_node_lookup_is_safe() {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    assert!(workspace.contains_node("main"));

    assert!(!workspace.contains_node("MAIN"));

    assert!(workspace.node("missing").is_none());
}

#[test]
fn validates_compressible_workspace() {
    let metadata = ArchiveMetadata::from_json(COMPRESSIBLE_METADATA).unwrap();

    let archive = validate_source_archive(COMPRESSIBLE_ARCHIVE, &metadata).unwrap();

    let workspace = validate_workspace_hierarchy(&archive).unwrap();

    assert_eq!(workspace.node_count(), 1);
    assert_eq!(workspace.file_count(), 1);
    assert_eq!(workspace.folder_count(), 0);

    let node = &workspace.nodes()[0];

    assert_eq!(node.name(), "repetitive.py");
    assert_eq!(node.parent_id(), None);
    assert!(node.is_file());
}

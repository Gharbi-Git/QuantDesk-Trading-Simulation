use quantdesk_strategy_runner::runtime::source_archive::{ArchiveMetadata, validate_source_archive};
use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;
use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

const ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v2/native.zip");
const METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v2/native.json");

#[test]
fn native_parquet_bytes_survive_and_binary_python_is_not_runnable() {
    let metadata = ArchiveMetadata::from_json(METADATA).unwrap();
    let archive = validate_source_archive(ARCHIVE, &metadata).unwrap();
    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();
    let workspace = validate_workspace_paths(&hierarchy).unwrap();
    assert_eq!(workspace.path("price"), Some("data/prices.parquet"));
    let bytes = workspace.file_bytes("price").unwrap();
    assert!(bytes.starts_with(b"PAR1") && bytes.ends_with(b"PAR1"));
    assert_eq!(workspace.file_bytes("not-runnable"), Some(b"\xff\x00".as_slice()));
    assert!(workspace.resolve_python_entry_point("not-runnable").is_err());
    assert_eq!(workspace.resolve_python_entry_point("main").unwrap(), "main.py");
}

#[test]
fn legacy_version_cannot_read_binary_payload() {
    let mut metadata = ArchiveMetadata::from_json(METADATA).unwrap();
    metadata.format_version = "1.0".to_owned();
    assert!(validate_source_archive(ARCHIVE, &metadata).is_err());
}

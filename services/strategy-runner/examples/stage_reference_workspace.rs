//! M05 Phase 6.3E controlled reference workspace staging.
//!
//! This example only stages the embedded M03 reference
//! archive into a dedicated development Docker volume.
//!
//! It does not accept arbitrary archives or launch Python.
//!
//! The trusted external test harness owns the volume
//! lifecycle and removes it after all containers stop.

#[cfg(target_os = "linux")]
fn main() -> Result<(), Box<dyn std::error::Error>> {
    use std::path::Path;

    use quantdesk_strategy_runner::runtime::source_archive::{
        ArchiveMetadata, validate_source_archive,
    };

    use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

    use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

    use quantdesk_strategy_runner::runtime::workspace_materialization::StagingRoot;

    const ARCHIVE: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

    const METADATA: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

    const ATTEMPT_ID: &str = "reference";
    const ENTRY_POINT_ID: &str = "main";
    const ENTRY_POINT_PATH: &str = "main.py";

    let metadata = ArchiveMetadata::from_json(METADATA)?;

    let archive = validate_source_archive(ARCHIVE, &metadata)?;

    println!("PASS source archive integrity");

    let hierarchy = validate_workspace_hierarchy(&archive)?;

    println!("PASS workspace hierarchy: {} nodes", hierarchy.node_count());

    let workspace = validate_workspace_paths(&hierarchy)?;

    println!("PASS portable workspace paths");

    let entry_point = workspace.verify_python_entry_point(ENTRY_POINT_ID, ENTRY_POINT_PATH)?;

    println!("PASS authorized entry point: {entry_point}");

    let root = StagingRoot::open(Path::new("/staging"))?;

    let staged = root.stage(ATTEMPT_ID, &workspace, ENTRY_POINT_ID, ENTRY_POINT_PATH)?;

    let source_path = staged
        .source_path()
        .ok_or_else(|| std::io::Error::other("Reference workspace was not staged."))?;

    let expected_path = Path::new("/staging/attempt-reference/workspace");

    if source_path != expected_path {
        return Err(std::io::Error::other("Unexpected reference workspace path.").into());
    }

    println!("PASS materialized workspace: {}", source_path.display());

    println!("SOURCE_DIGEST={}", staged.source_digest());

    println!("ENTRY_POINT={}", staged.entry_point());

    // Cleanup is deliberately delegated to the trusted
    // demonstration harness.
    //
    // This is a dedicated disposable Docker volume.
    // The harness removes it only after all containers
    // using it have been stopped and removed.

    println!("M05_REFERENCE_WORKSPACE_READY");

    Ok(())
}

#[cfg(not(target_os = "linux"))]
fn main() {
    eprintln!("Reference workspace staging requires Linux.");

    std::process::exit(1);
}

//! QuantDesk M05 trusted source provisioning helper.
//!
//! Supports independent planning, materialization
//! and read-only source verification.
//!
//! Never executes researcher code.
//! Never accesses the Docker socket.
//! Never issues execution authorization or receipts.

#[cfg(target_os = "linux")]
mod linux {
    use std::env;
    use std::error::Error;
    use std::fs::{self, File};
    use std::io::{self, Read};
    use std::os::unix::fs::MetadataExt;
    use std::path::Path;

    use quantdesk_strategy_runner::runtime::docker_source::SourceVolumePlan;

    use quantdesk_strategy_runner::runtime::sandbox_lifecycle::AttemptIdentity;

    use quantdesk_strategy_runner::runtime::sandbox_specification::SourceSelection;

    use quantdesk_strategy_runner::runtime::source_archive::{
        ArchiveMetadata, MAX_COMPRESSED_BYTES, validate_source_archive,
    };

    use quantdesk_strategy_runner::runtime::source_provisioning_input::{
        MAX_METADATA_BYTES, read_source_input,
    };

    use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

    use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

    use quantdesk_strategy_runner::runtime::workspace_materialization::{
        StagingRoot, stage_verified_source, verify_existing_source_layout,
    };

    use serde_json::json;

    const ARCHIVE_PATH: &str = "/input/source.zip";

    const METADATA_PATH: &str = "/input/source.json";

    const STAGING_PATH: &str = "/staging";

    const SEED_NAME: &str = ".quantdesk-source-volume-v1";

    const SEED_CONTENT: &[u8] = b"quantdesk-source-volume-v1\n";

    const PROVISIONER_UID: u32 = 65532;

    const PROVISIONER_GID: u32 = 65532;

    type ProvisioningResult<T> = Result<T, Box<dyn Error>>;

    fn invalid_input(message: &'static str) -> io::Error {
        io::Error::new(io::ErrorKind::InvalidInput, message)
    }

    /// Fixed-path input mode is retained for trusted
    /// development acceptance and diagnostics.
    ///
    /// Its input mount must be exclusively trusted
    /// and read-only.
    fn read_bounded(path: &Path, maximum: usize) -> io::Result<Vec<u8>> {
        let observed = fs::symlink_metadata(path)?;

        if !observed.is_file() || observed.len() > maximum as u64 {
            return Err(invalid_input("Invalid provisioning input."));
        }

        let file = File::open(path)?;

        let opened = file.metadata()?;

        if !opened.is_file()
            || opened.dev() != observed.dev()
            || opened.ino() != observed.ino()
            || opened.len() > maximum as u64
        {
            return Err(invalid_input("Provisioning input identity differs."));
        }

        let mut contents = Vec::new();

        file.take(maximum as u64 + 1).read_to_end(&mut contents)?;

        if contents.len() > maximum {
            return Err(invalid_input("Provisioning input exceeds its size limit."));
        }

        Ok(contents)
    }

    /// Verifies the exact expected volume-root layout.
    ///
    /// A fresh volume contains only the seed.
    /// A populated volume contains the seed and exactly
    /// one expected attempt directory.
    fn verify_volume_root(root: &StagingRoot, expected_attempt: Option<&str>) -> io::Result<()> {
        let root_metadata = fs::symlink_metadata(root.path())?;

        if !root_metadata.is_dir()
            || root_metadata.uid() != PROVISIONER_UID
            || root_metadata.gid() != PROVISIONER_GID
            || root_metadata.mode() & 0o7777 != 0o700
        {
            return Err(invalid_input("Invalid private provisioning root."));
        }

        let mut seed_seen = false;

        let mut attempt_seen = false;

        for entry in fs::read_dir(root.path())? {
            let entry = entry?;

            let filename = entry.file_name();

            let name = filename
                .to_str()
                .ok_or_else(|| invalid_input("Invalid provisioning root filename."))?;

            if name == SEED_NAME && !seed_seen {
                let metadata = fs::symlink_metadata(entry.path())?;

                if !metadata.is_file()
                    || metadata.uid() != PROVISIONER_UID
                    || metadata.gid() != PROVISIONER_GID
                    || metadata.nlink() != 1
                    || metadata.mode() & 0o7777 != 0o444
                    || metadata.dev() != root_metadata.dev()
                    || metadata.len() != SEED_CONTENT.len() as u64
                {
                    return Err(invalid_input("Invalid provisioning seed metadata."));
                }

                let contents = read_bounded(&entry.path(), SEED_CONTENT.len())?;

                if contents.as_slice() != SEED_CONTENT {
                    return Err(invalid_input("Invalid provisioning seed contents."));
                }

                seed_seen = true;
            } else if expected_attempt == Some(name) && !attempt_seen {
                let metadata = fs::symlink_metadata(entry.path())?;

                if !metadata.is_dir()
                    || metadata.uid() != PROVISIONER_UID
                    || metadata.gid() != PROVISIONER_GID
                    || metadata.mode() & 0o7777 != 0o700
                    || metadata.dev() != root_metadata.dev()
                {
                    return Err(invalid_input("Invalid existing attempt directory."));
                }

                attempt_seen = true;
            } else {
                return Err(invalid_input(
                    "Provisioning root contains unexpected entries.",
                ));
            }
        }

        if !seed_seen || attempt_seen != expected_attempt.is_some() {
            return Err(invalid_input("Incomplete provisioning root layout."));
        }

        Ok(())
    }

    pub fn run() -> ProvisioningResult<()> {
        let mut arguments = env::args().skip(1).collect::<Vec<_>>();

        // Preserve the original nine-argument contract.
        //
        // The optional final --stdin flag selects the
        // versioned bounded binary transfer protocol.
        let stdin_input = arguments.last().is_some_and(|value| value == "--stdin");

        if stdin_input {
            arguments.pop();
        }

        let [
            mode,
            engine_id,
            execution_id,
            attempt_id,
            worker_id,
            fence_generation,
            expected_digest,
            entry_point_file_id,
            entry_point_path,
        ] = arguments.as_slice()
        else {
            return Err(invalid_input("Invalid provisioning arguments.").into());
        };

        if !matches!(mode.as_str(), "plan" | "stage" | "verify") {
            return Err(invalid_input("Unsupported provisioning operation.").into());
        }

        let attempt = AttemptIdentity::new(
            execution_id,
            attempt_id,
            worker_id,
            fence_generation.parse::<u64>()?,
        )?;

        // Retain the input owner for the lifetime
        // of archive and workspace validation.
        let stdin_document;

        let file_metadata;

        let file_archive;

        let (metadata_bytes, archive_bytes,market) = if stdin_input {
            stdin_document = read_source_input(io::stdin().lock())?;

            (stdin_document.metadata(), stdin_document.archive(),stdin_document.market())
        } else {
            file_metadata = read_bounded(Path::new(METADATA_PATH), MAX_METADATA_BYTES)?;

            file_archive = read_bounded(Path::new(ARCHIVE_PATH), MAX_COMPRESSED_BYTES)?;

            (file_metadata.as_slice(), file_archive.as_slice(), &[][..])
        };

        // Revalidate the source independently,
        // regardless of how the bytes arrived.
        let metadata = ArchiveMetadata::from_json(metadata_bytes)?;

        let archive = validate_source_archive(archive_bytes, &metadata)?;

        let hierarchy = validate_workspace_hierarchy(&archive)?;

        let workspace = validate_workspace_paths(&hierarchy)?;

        let plan = SourceVolumePlan::from_workspace(
            attempt,
            engine_id,
            &workspace,
            SourceSelection {
                archive_digest: expected_digest,
                entry_point_file_id,
                entry_point_path,
            },
        )?;

        let expected_attempt = format!("attempt-{}", plan.attempt().attempt_id(),);

        let document = json!({
            "volumeName": plan.name(),
            "workspaceSubpath": plan.subpath(),
            "archiveDigest": plan.archive_digest(),
            "labels": plan.labels(),
        });

        let encoded_document = serde_json::to_string(&document)?;

        if mode == "plan" {
            println!("{encoded_document}");
            return Ok(());
        }

        let root = StagingRoot::open(Path::new(STAGING_PATH))?;

        match mode.as_str() {
            "stage" => {
                // No adoption of a populated volume.
                verify_volume_root(&root, None)?;

                let verified = stage_verified_source(&root, plan, &workspace)?;

                verified.verify_contents(&workspace)?;
                if !market.is_empty(){quantdesk_strategy_runner::runtime::market_datasets::materialize::stage(verified.attempt_path(),market)?;}

                verify_volume_root(&root, Some(expected_attempt.as_str()))?;

                println!("{encoded_document}");

                println!("M05_SOURCE_VOLUME_POPULATED_OK");
            }

            "verify" => {
                // No writable operations are performed
                // in this independent verification path.
                verify_volume_root(&root, Some(expected_attempt.as_str()))?;

                verify_existing_source_layout(&root,&plan,&workspace,!market.is_empty())?;
                if !market.is_empty(){quantdesk_strategy_runner::runtime::market_datasets::materialize::verify(&root.path().join(&expected_attempt),market)?;}

                verify_volume_root(&root, Some(expected_attempt.as_str()))?;

                println!("{encoded_document}");

                println!("M05_SOURCE_VOLUME_VERIFIED_OK");
            }

            _ => unreachable!("Mode was validated before source processing"),
        }

        Ok(())
    }
}

#[cfg(target_os = "linux")]
fn main() {
    if let Err(error) = linux::run() {
        eprintln!("M05 source provisioning failed: {error}");

        std::process::exit(1);
    }
}

#[cfg(not(target_os = "linux"))]
fn main() {
    eprintln!("M05 source provisioning requires Linux.");

    std::process::exit(1);
}

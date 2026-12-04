//! Controlled M05 source binding demonstration.
//!
//! Uses only the embedded M03 portable archive.
//! Arguments and staging observations are supplied
//! by trusted development infrastructure.
//!
//! No researcher job, arbitrary archive or
//! researcher-controlled command is accepted.

use std::error::Error;
use std::io;
use std::path::PathBuf;
use std::time::{Duration, Instant};

use quantdesk_strategy_runner::runtime::docker_source::{
    SourceVolumePlan, TrustedStagingReceipt, verify_prepared_source,
};

use quantdesk_strategy_runner::runtime::docker_transport::DockerTransport;

use quantdesk_strategy_runner::runtime::sandbox_lifecycle::AttemptIdentity;

use quantdesk_strategy_runner::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES, RESOURCE_PROFILE_ID,
    STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
};

use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};

use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;

use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;

use serde_json::json;

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

fn specification(
    execution_id: &str,
    image_id: &str,
    python_version: &str,
) -> Result<SandboxSpecification, Box<dyn Error>> {
    let metadata = ArchiveMetadata::from_json(PORTABLE_METADATA)?;

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata)?;

    let hierarchy = validate_workspace_hierarchy(&archive)?;

    let workspace = validate_workspace_paths(&hierarchy)?;

    let approved = ApprovedEnvironment::new(
        EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            // Development placeholder only.
            digest: format!("sha256:{}", "a".repeat(64)),

            python_version: python_version.to_owned(),
        },
        image_id,
    )?;

    // "reference" matches the existing trusted
    // stage_reference_workspace example.
    let attempt = AttemptIdentity::new(execution_id, "reference", "worker-local", 1)?;

    let parameters = json!({});

    let request = LaunchRequest {
        attempt,

        mode: "SCRIPT",

        source: SourceSelection {
            archive_digest: workspace.digest(),

            entry_point_file_id: "main",

            entry_point_path: "main.py",
        },

        environment: approved.identity(),

        resource_profile_id: RESOURCE_PROFILE_ID,

        policy_version: POLICY_VERSION,

        limits: STANDARD_SCRIPT_LIMITS,

        parameters: &parameters,

        datasets: &[],

        required_capabilities: &REQUIRED_CAPABILITIES,
    };

    Ok(SandboxSpecification::new(request, &approved, &workspace)?)
}

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), Box<dyn Error>> {
    let arguments: Vec<String> = std::env::args().skip(1).collect();

    let [
        mode,
        executable,
        configuration,
        engine_id,
        execution_id,
        image_id,
        python_version,
        remaining @ ..,
    ] = arguments.as_slice()
    else {
        return Err(usage_error().into());
    };

    let specification = specification(execution_id, image_id, python_version)?;

    let plan = SourceVolumePlan::new(&specification, engine_id)?;

    match (mode.as_str(), remaining) {
        ("plan", []) => {
            let document = json!({
                "name": plan.name(),
                "subpath": plan.subpath(),
                "labels": plan.labels(),
            });

            println!("{document}");
        }

        (
            "verify",
            [
                observed_volume_name,
                observed_digest,
                observed_entry_point,
                observed_subpath,
            ],
        ) => {
            let transport = DockerTransport::new(
                PathBuf::from(executable.as_str()),
                PathBuf::from(configuration.as_str()),
            )?;

            // The trusted demonstration harness
            // supplies digest, path and materialization
            // observations from its staging container.
            //
            // The full attempt identity and stable
            // main-file identity are provided by the
            // fixed development harness context.
            let receipt = TrustedStagingReceipt {
                attempt: specification.attempt().clone(),

                engine_id: engine_id.to_owned(),

                volume_name: observed_volume_name.to_owned(),

                workspace_subpath: observed_subpath.to_owned(),

                archive_digest: observed_digest.to_owned(),

                entry_point_file_id: "main".to_owned(),

                entry_point_path: observed_entry_point.to_owned(),
            };

            let binding = verify_prepared_source(
                &transport,
                plan,
                &receipt,
                Instant::now() + Duration::from_secs(30),
            )
            .await?;

            if !binding.matches_specification(&specification) {
                return Err(io::Error::other("Prepared source binding mismatch.").into());
            }

            println!("PASS configured engine identity");

            println!("PASS dedicated local source volume");

            println!("PASS exact attempt and fencing labels");

            println!("PASS trusted staging receipt");

            println!("PASS authorized archive digest");

            println!("PASS authorized Python entry point");

            println!("PASS fixed read-only mount specification");

            println!("MOUNT={}", binding.mount_argument());

            println!("M05_PREPARED_SOURCE_BINDING_OK");
        }

        _ => {
            return Err(usage_error().into());
        }
    }

    Ok(())
}

fn usage_error() -> io::Error {
    io::Error::new(
        io::ErrorKind::InvalidInput,
        "Usage: docker_source_smoke \
         <plan|verify> \
         <docker-executable> \
         <empty-config-directory> \
         <engine-id> \
         <execution-id> \
         <approved-image-id> \
         <python-version> \
         [volume-name digest entry-point subpath]",
    )
}

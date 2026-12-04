//! Controlled M05 source and container demonstration.
//!
//! Uses only the embedded M03 portable archive.
//! No researcher jobs or arbitrary archives.
//!
//! The create mode allocates a container without
//! starting it. Cleanup is performed separately
//! by the trusted development harness.

use std::error::Error;
use std::io;
use std::path::PathBuf;
use std::time::{Duration, Instant};

use quantdesk_strategy_runner::runtime::docker_container::{
    CreationRequest, create_unstarted, expected_container_name,
};
use quantdesk_strategy_runner::runtime::docker_inspection::{VerificationRequest, verify_created};

use quantdesk_strategy_runner::runtime::docker_source::{
    SourceVolumePlan, TrustedStagingReceipt, verify_prepared_source,
};
use quantdesk_strategy_runner::runtime::docker_start::{StartError, start_reference};
use quantdesk_strategy_runner::runtime::docker_transport::DockerTransport;

use quantdesk_strategy_runner::runtime::sandbox_lifecycle::{
    AttemptIdentity, SandboxLifecycle, SandboxPhase,
};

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

            // Development placeholder.
            // Phase 7 supplies the approved
            // catalog environment digest.
            digest: format!("sha256:{}", "a".repeat(64)),

            python_version: python_version.to_owned(),
        },
        image_id,
    )?;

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

    if mode == "plan" {
        if !remaining.is_empty() {
            return Err(usage_error().into());
        }

        let document = json!({
            "name": plan.name(),
            "subpath": plan.subpath(),
            "labels": plan.labels(),

            "containerName":
                expected_container_name(&plan),
        });

        println!("{document}");

        return Ok(());
    }

    let [
        observed_volume_name,
        observed_digest,
        observed_entry_point,
        observed_subpath,
        extra @ ..,
    ] = remaining
    else {
        return Err(usage_error().into());
    };

    let base_reference = match (mode.as_str(), extra) {
        ("verify", []) => None,

        ("create", [base_reference]) => Some(base_reference.as_str()),

        _ => {
            return Err(usage_error().into());
        }
    };

    let transport = DockerTransport::new(
        PathBuf::from(executable.as_str()),
        PathBuf::from(configuration.as_str()),
    )?;

    let receipt = TrustedStagingReceipt {
        attempt: specification.attempt().clone(),

        engine_id: engine_id.to_owned(),

        volume_name: observed_volume_name.to_owned(),

        workspace_subpath: observed_subpath.to_owned(),

        archive_digest: observed_digest.to_owned(),

        entry_point_file_id: "main".to_owned(),

        entry_point_path: observed_entry_point.to_owned(),
    };

    let Some(base_reference) = base_reference else {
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

        println!("MOUNT={}", binding.mount_argument(),);

        println!("M05_PREPARED_SOURCE_BINDING_OK",);

        return Ok(());
    };

    let approved = ApprovedEnvironment::new(
        specification.environment().clone(),
        specification.image_id(),
    )?;

    let mut lifecycle = SandboxLifecycle::new(specification.attempt().clone());

    // Print the deterministic name before any
    // creation side effect. This gives the trusted
    // operator a targeted reconciliation identity.
    println!("CONTAINER_NAME={}", expected_container_name(&plan),);

    let request = CreationRequest {
        specification: &specification,

        approved_environment: &approved,

        expected_base_reference: base_reference,

        source_plan: plan,

        staging_receipt: &receipt,
    };

    let creation = match create_unstarted(
        &transport,
        &mut lifecycle,
        request,
        Instant::now() + Duration::from_secs(60),
    )
    .await
    {
        Ok(creation) => creation,

        Err(error) => {
            eprintln!("LIFECYCLE_PHASE={:?}", lifecycle.phase(),);

            return Err(error.into());
        }
    };

    if lifecycle.phase() != SandboxPhase::Creating
        || lifecycle.launch_requested()
        || lifecycle.launch_observed()
    {
        return Err(io::Error::other("Unexpected creation lifecycle.").into());
    }

    println!("PASS approved image preflight");
    println!("PASS prepared source preflight");
    println!("PASS immutable creation plan");
    println!("PASS bounded Docker creation response");

    println!("CONTAINER_ID={}", creation.identity().runtime_id(),);

    println!("LIFECYCLE_PHASE={:?}", lifecycle.phase(),);

    println!("M05_CONTAINER_CREATION_RESPONSE_OK");

    // Creation alone does not authorize startup.
    // Independently inspect actual daemon metadata.
    let verification = verify_created(
        &transport,
        &mut lifecycle,
        VerificationRequest {
            creation: &creation,
            specification: &specification,
            approved_environment: &approved,
            expected_base_reference: base_reference,
            staging_receipt: &receipt,
        },
        Instant::now() + Duration::from_secs(60),
    )
    .await;

    if let Err(error) = verification {
        eprintln!("LIFECYCLE_PHASE={:?}", lifecycle.phase(),);

        return Err(error.into());
    }

    if lifecycle.phase() != SandboxPhase::Created
        || lifecycle.sandbox() != Some(creation.identity())
        || lifecycle.launch_requested()
        || lifecycle.launch_observed()
    {
        return Err(io::Error::other("Unexpected verified sandbox lifecycle.").into());
    }

    println!("PASS independent container identity");
    println!("PASS container has never started");
    println!("PASS exact Python process configuration");
    println!("PASS approved image environment and labels");
    println!("PASS resource and isolation configuration");
    println!("PASS exact read-only source mount");
    println!("PASS approved temporary filesystems");
    println!("PASS no unexpected host access");

    println!("VERIFIED_LIFECYCLE_PHASE={:?}", lifecycle.phase(),);

    println!("M05_CONTAINER_POLICY_VERIFICATION_OK");

    // Preserve the existing creation-only demonstration.
    // Live execution requires explicit development opt-in.
    if std::env::var("QUANTDESK_M05_RUN_REFERENCE").as_deref() != Ok("1") {
        return Ok(());
    }

    println!("BEGIN reference execution");

    let started = Instant::now();

    let execution = start_reference(
        &transport,
        &mut lifecycle,
        VerificationRequest {
            creation: &creation,
            specification: &specification,
            approved_environment: &approved,
            expected_base_reference: base_reference,
            staging_receipt: &receipt,
        },
        started + Duration::from_secs(60),
    )
    .await;

    let exit = match execution {
        Ok(exit) => exit,

        Err(error) => {
            eprintln!("LIFECYCLE_PHASE={:?}", lifecycle.phase(),);

            eprintln!(
                "RECONCILE_CONTAINER_ID={}",
                creation.identity().runtime_id(),
            );

            return Err(error.into());
        }
    };

    if lifecycle.phase() != SandboxPhase::ProcessExited
        || lifecycle.sandbox() != Some(creation.identity())
        || !lifecycle.launch_requested()
        || !lifecycle.launch_observed()
    {
        return Err(io::Error::other("Unexpected post-execution lifecycle.").into());
    }

    println!("PASS verified launch intent");
    println!("PASS authoritative launch observation");
    println!("PASS authoritative process exit");

    println!("EXIT_CODE={}", exit.exit_code);
    println!("OOM_KILLED={}", exit.oom_killed);

    println!("EXECUTION_OBSERVATION_MS={}", started.elapsed().as_millis(),);

    if exit.exit_code != 0 || exit.oom_killed {
        return Err(io::Error::other("Reference Python execution failed.").into());
    }

    // Attempting another launch using the same
    // completed lifecycle must fail before Docker
    // receives another start command.
    let duplicate = start_reference(
        &transport,
        &mut lifecycle,
        VerificationRequest {
            creation: &creation,
            specification: &specification,
            approved_environment: &approved,
            expected_base_reference: base_reference,
            staging_receipt: &receipt,
        },
        Instant::now() + Duration::from_secs(10),
    )
    .await;

    if !matches!(duplicate, Err(StartError::InvalidLifecycle))
        || lifecycle.phase() != SandboxPhase::ProcessExited
    {
        return Err(io::Error::other("Duplicate launch was not safely rejected.").into());
    }

    println!("PASS duplicate launch rejected");

    println!("FINAL_LIFECYCLE_PHASE={:?}", lifecycle.phase(),);

    println!("M05_REFERENCE_EXECUTION_OK");

    Ok(())
}

fn usage_error() -> io::Error {
    io::Error::new(
        io::ErrorKind::InvalidInput,
        "Usage: docker_source_smoke \
         <plan|verify|create> \
         <docker-executable> \
         <empty-config-directory> \
         <engine-id> \
         <execution-id> \
         <approved-image-id> \
         <python-version> \
         [volume-name digest entry-point subpath] \
         [base-reference for create mode]",
    )
}

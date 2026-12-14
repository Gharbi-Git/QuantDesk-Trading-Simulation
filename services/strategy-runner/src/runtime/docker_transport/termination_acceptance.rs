//! M05 E6.3c.1 — Native termination acceptance.
//!
//! Exercises actual isolated Python workloads through
//! trusted immutable source preparation and the owned
//! native execution supervisor.
//!
//! Requires a dedicated trusted Linux acceptance host.
//! No researcher container receives infrastructure access.

use std::fs;
use std::os::unix::fs::DirBuilderExt;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};

use serde_json::json;
use tokio::sync::oneshot;

use super::DockerTransport;
use super::owned_source_preparation::{
    OwnedSourcePreparation, SourcePreparationPhase, dispose_verified_prepared_volume,
};

use crate::runtime::attempt_cgroup::{AttemptCgroupPlan, CgroupDriver};

use crate::runtime::cgroup_observer::{CgroupObserver, TreeKillState};

use crate::runtime::docker_container::CreationRequest;
use crate::runtime::docker_engine::verify_engine;
use crate::runtime::docker_source::SourceVolumePlan;

use crate::runtime::owned_reference_supervisor::OwnedReferenceSupervisor;

use crate::runtime::owned_termination::GracefulStopState;

use crate::runtime::sandbox_lifecycle::{
    AttemptIdentity, QuiescenceEvidence, SandboxPhase, StopReason,
};

use crate::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity, LaunchRequest, POLICY_VERSION, REQUIRED_CAPABILITIES, RESOURCE_PROFILE_ID,
    STANDARD_SCRIPT_LIMITS, SandboxSpecification, SourceSelection,
};

use crate::runtime::source_archive::{
    ArchiveMetadata, compute_archive_digest, validate_source_archive,
};

use crate::runtime::validated_workspace::validate_workspace_paths;

use crate::runtime::workspace_manifest::validate_workspace_hierarchy;

// -----------------------------------------------------
// Acceptance-only Python workloads
// -----------------------------------------------------

const GRACEFUL_SCRIPT: &str = r#"
import signal
import subprocess
import sys
import time

signal.signal(signal.SIGTERM, lambda signum, frame: sys.exit(143))

children = [
    subprocess.Popen(
        [sys.executable, "-c", "import time; time.sleep(90)"]
    )
    for _ in range(2)
]

time.sleep(90)
"#;

const RESISTANT_SCRIPT: &str = r#"
import signal
import subprocess
import sys
import time

signal.signal(signal.SIGTERM, signal.SIG_IGN)

children = [
    subprocess.Popen(
        [sys.executable, "-c", "import time; time.sleep(90)"]
    )
    for _ in range(2)
]

time.sleep(90)
"#;

const EXECUTION_BUDGET: Duration = Duration::from_secs(25);

const PREPARATION_BUDGET: Duration = Duration::from_secs(60);

const STANDARD_POST_EXECUTION_BUDGET: Duration = Duration::from_secs(60);

const SHORT_POST_EXECUTION_BUDGET: Duration = Duration::from_secs(10);

const OBSERVATION_INTERVAL: Duration = Duration::from_millis(50);

// -----------------------------------------------------
// Deterministic source archive fixture
// -----------------------------------------------------

fn push_u16(output: &mut Vec<u8>, value: u16) {
    output.extend_from_slice(&value.to_le_bytes());
}

fn push_u32(output: &mut Vec<u8>, value: u32) {
    output.extend_from_slice(&value.to_le_bytes());
}

/// Constructs an ordinary stored ZIP entry.
///
/// All lengths, CRC fields, local offsets and
/// central-directory metadata are deterministic.
///
/// This helper is compiled only into acceptance
/// and regression test builds.
fn append_stored_entry(local: &mut Vec<u8>, central: &mut Vec<u8>, name: &str, content: &[u8]) {
    let name_bytes = name.as_bytes();

    let name_length = u16::try_from(name_bytes.len()).unwrap();

    let size = u32::try_from(content.len()).unwrap();

    let offset = u32::try_from(local.len()).unwrap();

    let crc = crc32fast::hash(content);

    // Local file header.
    push_u32(local, 0x0403_4b50);

    push_u16(local, 20); // Extraction version.
    push_u16(local, 0); // Flags.
    push_u16(local, 0); // Stored method.
    push_u16(local, 0); // DOS time.
    push_u16(local, 0x0021); // DOS date.

    push_u32(local, crc);
    push_u32(local, size);
    push_u32(local, size);

    push_u16(local, name_length);
    push_u16(local, 0); // Extra field length.

    local.extend_from_slice(name_bytes);
    local.extend_from_slice(content);

    // Central directory entry.
    push_u32(central, 0x0201_4b50);

    push_u16(central, 20); // Version made by.
    push_u16(central, 20); // Extraction version.
    push_u16(central, 0); // Flags.
    push_u16(central, 0); // Stored method.
    push_u16(central, 0); // DOS time.
    push_u16(central, 0x0021); // DOS date.

    push_u32(central, crc);
    push_u32(central, size);
    push_u32(central, size);

    push_u16(central, name_length);
    push_u16(central, 0); // Extra field length.
    push_u16(central, 0); // Comment length.
    push_u16(central, 0); // Disk number.
    push_u16(central, 0); // Internal attributes.

    push_u32(central, 0); // External attributes.
    push_u32(central, offset);

    central.extend_from_slice(name_bytes);
}

/// Returns complete M03 metadata and archive bytes.
///
/// No synthetic staging receipt is constructed.
/// The real source owner must independently validate
/// and provision this archive before execution.
fn build_source_fixture(script: &str) -> (Vec<u8>, Vec<u8>) {
    let manifest = serde_json::to_vec(&json!({
        "formatVersion": "1.0",
        "nodes": [
            {
                "id": "main",
                "parentId": null,
                "name": "main.py",
                "kind": "file"
            }
        ]
    }))
    .unwrap();

    let mut archive = Vec::new();
    let mut central = Vec::new();

    append_stored_entry(&mut archive, &mut central, "manifest.json", &manifest);

    append_stored_entry(
        &mut archive,
        &mut central,
        "source/main.py",
        script.as_bytes(),
    );

    let central_offset = u32::try_from(archive.len()).unwrap();

    let central_size = u32::try_from(central.len()).unwrap();

    archive.extend_from_slice(&central);

    // End of central directory.
    push_u32(&mut archive, 0x0605_4b50);

    push_u16(&mut archive, 0); // Disk.
    push_u16(&mut archive, 0); // Central disk.

    push_u16(&mut archive, 2); // Disk entries.
    push_u16(&mut archive, 2); // Total entries.

    push_u32(&mut archive, central_size);
    push_u32(&mut archive, central_offset);

    push_u16(&mut archive, 0); // Comment length.

    let metadata = serde_json::to_vec(&json!({
        "formatVersion": "1.0",

        "digest":
            compute_archive_digest(&archive),

        "compressedSizeBytes":
            archive.len(),

        "uncompressedSizeBytes":
            manifest.len() + script.len(),

        "entryCount": 2
    }))
    .unwrap();

    (metadata, archive)
}

// -----------------------------------------------------
// Acceptance scenario definitions
// -----------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum TerminationCase {
    GracefulCancellation,

    ResistantDeadline,

    DirectNativeDeadline,
}

impl TerminationCase {
    fn name(self) -> &'static str {
        match self {
            Self::GracefulCancellation => "graceful-cancellation",

            Self::ResistantDeadline => "resistant-deadline",

            Self::DirectNativeDeadline => "direct-native-deadline",
        }
    }

    fn script(self) -> &'static str {
        match self {
            Self::GracefulCancellation => GRACEFUL_SCRIPT,

            Self::ResistantDeadline | Self::DirectNativeDeadline => RESISTANT_SCRIPT,
        }
    }

    fn expected_reason(self) -> StopReason {
        match self {
            Self::GracefulCancellation => StopReason::UserCancelled,

            Self::ResistantDeadline | Self::DirectNativeDeadline => StopReason::DeadlineExceeded,
        }
    }

    fn expected_exit_code(self) -> i32 {
        match self {
            Self::GracefulCancellation => 143,

            Self::ResistantDeadline | Self::DirectNativeDeadline => 137,
        }
    }

    fn post_execution_budget(self) -> Duration {
        match self {
            Self::DirectNativeDeadline => SHORT_POST_EXECUTION_BUDGET,

            Self::GracefulCancellation | Self::ResistantDeadline => STANDARD_POST_EXECUTION_BUDGET,
        }
    }

    fn cancel_when_ready(self) -> bool {
        self == Self::GracefulCancellation
    }
}

// -----------------------------------------------------
// Trusted test environment
// -----------------------------------------------------

struct AcceptanceEnvironment {
    run_id: String,

    engine_id: String,

    provisioner_image_id: String,

    base_reference: String,

    approved: ApprovedEnvironment,
}

fn required_environment(name: &str) -> String {
    let value =
        std::env::var(name).unwrap_or_else(|_| panic!("Missing acceptance environment: {name}"));

    assert!(!value.is_empty());

    value
}

impl AcceptanceEnvironment {
    fn from_environment() -> Self {
        let run_id = required_environment("QUANTDESK_E54_RUN_ID");

        assert_eq!(run_id.len(), 32);

        assert!(
            run_id
                .bytes()
                .all(|byte| { byte.is_ascii_digit() || matches!(byte, b'a'..=b'f') })
        );

        let engine_id = required_environment("QUANTDESK_E54_ENGINE_ID");

        let provisioner_image_id = required_environment("QUANTDESK_E54_PROVISIONER_IMAGE_ID");

        let runtime_image_id = required_environment("QUANTDESK_E54_RUNTIME_IMAGE_ID");

        let base_reference = required_environment("QUANTDESK_E54_BASE_REFERENCE");

        let python_version = required_environment("QUANTDESK_E54_PYTHON_VERSION");

        let identity = EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            digest: format!("sha256:{}", "a".repeat(64),),

            python_version,
        };

        let approved = ApprovedEnvironment::new(identity, &runtime_image_id).unwrap();

        Self {
            run_id,
            engine_id,
            provisioner_image_id,
            base_reference,
            approved,
        }
    }

    fn create_configuration_directory(&self) -> PathBuf {
        let directory = PathBuf::from(format!("/tmp/quantdesk-e63c-{}", self.run_id,));

        let mut builder = fs::DirBuilder::new();

        builder.mode(0o700);

        builder.create(&directory).unwrap();

        directory
    }
}
// -----------------------------------------------------
// Independent workload population observation
// -----------------------------------------------------
/// Waits for the exact container identity issued
/// by verified preparation.
///
/// The observer derives the expected child cgroup
/// from the original immutable attempt plan.
///
/// Cancellation is requested only after at least
/// three native tasks are independently observed.
///
/// The startup gate itself does not create these
/// two additional workload processes.
/// Independently identifies the two Python child
/// processes created by the actual researcher script.
///
/// Native task counts alone cannot establish that
/// the trusted startup gate has been released.
///
/// This acceptance-only operation performs read-only
/// observations of the exact expected child cgroup.
fn count_researcher_children(path: &crate::runtime::cgroup_observer::CgroupPath) -> usize {
    use crate::runtime::attempt_cgroup::parse_unified_membership;

    let process_document = format!("/sys/fs/cgroup{}/cgroup.procs", path.as_str(),);

    let Ok(processes) = fs::read_to_string(process_document) else {
        return 0;
    };

    let mut verified = std::collections::BTreeSet::new();

    for line in processes.lines() {
        let Ok(pid) = line.parse::<u32>() else {
            continue;
        };

        if pid == 0 {
            continue;
        }

        let membership_path = format!("/proc/{pid}/cgroup");

        let command_line_path = format!("/proc/{pid}/cmdline");

        // Verify original native membership.
        let Ok(first_membership) = fs::read(&membership_path) else {
            continue;
        };

        let Ok(first_path) = parse_unified_membership(&first_membership) else {
            continue;
        };

        if &first_path != path {
            continue;
        }

        // Inspect the actual process arguments.
        let Ok(command_line) = fs::read(&command_line_path) else {
            continue;
        };

        let Some(command_line) = command_line.strip_suffix(&[0]) else {
            continue;
        };

        let arguments: Vec<&[u8]> = command_line.split(|&byte| byte == 0).collect();

        // Both acceptance scripts create exactly
        // two Python children with this argument
        // vector. The trusted startup gate does
        // not execute this command.
        if arguments.len() != 3
            || arguments[0].is_empty()
            || arguments[1] != b"-c"
            || arguments[2] != b"import time; time.sleep(90)"
        {
            continue;
        }

        // Recheck native membership after inspecting
        // the command line.
        let Ok(second_membership) = fs::read(&membership_path) else {
            continue;
        };

        let Ok(second_path) = parse_unified_membership(&second_membership) else {
            continue;
        };

        if &second_path != path {
            continue;
        }

        verified.insert(pid);
    }

    verified.len()
}

/// Waits for actual execution of the selected
/// researcher script, demonstrated by its two
/// independently identified child processes.
///
/// Never requests cancellation merely because
/// the startup gate has populated its cgroup.
async fn observe_workload_population(
    plan: &AttemptCgroupPlan,
    receiver: oneshot::Receiver<String>,
    cancellation: &AtomicBool,
    cancel_when_ready: bool,
    deadline: Instant,
) -> u64 {
    let container_id =
        match tokio::time::timeout_at(tokio::time::Instant::from_std(deadline), receiver).await {
            Ok(Ok(identity)) => identity,

            _ => return 0,
        };

    let path = plan.expected_container_path(&container_id).unwrap();

    let mut observer: Option<CgroupObserver> = None;

    loop {
        if Instant::now() >= deadline {
            println!("WORKLOAD_READINESS_DEADLINE_ELAPSED");

            return 0;
        }

        if observer.is_none() {
            observer = CgroupObserver::open(path.clone()).ok();
        }

        if let Some(observer) = &observer
            && let Ok(first_snapshot) = observer.observe_resources()
            && first_snapshot.counters.pids_current >= 3
        {
            // Task count is only a preliminary
            // observation, never readiness proof.
            let researcher_children = count_researcher_children(&path);

            if researcher_children == 2
                && let Ok(second_snapshot) = observer.observe_resources()
                && second_snapshot.counters.pids_current >= 3
                && Instant::now() < deadline
            {
                let count = second_snapshot.counters.pids_current;

                println!("VERIFIED_RESEARCHER_CHILDREN={researcher_children}");

                println!("OBSERVED_WORKLOAD_TASKS={count}");

                println!("PASS actual researcher workload readiness");

                if cancel_when_ready {
                    cancellation.store(true, Ordering::Release);

                    println!("PASS cancellation requested after live workload observation");
                }

                return count;
            }
        }

        let remaining = deadline.saturating_duration_since(Instant::now());

        tokio::time::sleep(OBSERVATION_INTERVAL.min(remaining)).await;
    }
}

// -----------------------------------------------------
// Real immutable source to terminated execution
// -----------------------------------------------------

async fn run_termination_case(
    transport: &DockerTransport,
    environment: &AcceptanceEnvironment,
    case: TerminationCase,
) {
    println!();
    println!("TERMINATION_CASE={}", case.name(),);

    // -------------------------------------------------
    // 1. Generate and validate an immutable source
    // -------------------------------------------------

    let (metadata_bytes, archive_bytes) = build_source_fixture(case.script());

    let metadata = ArchiveMetadata::from_json(&metadata_bytes).unwrap();

    let archive = validate_source_archive(&archive_bytes, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    let execution_id = format!("e63c-{}-{}", environment.run_id, case.name(),);

    let attempt =
        AttemptIdentity::new(&execution_id, "attempt-001", "worker-linux-acceptance", 1).unwrap();

    let parameters = json!({});

    let specification = SandboxSpecification::new(
        LaunchRequest {
            attempt,

            mode: "SCRIPT",

            source: SourceSelection {
                archive_digest: workspace.digest(),

                entry_point_file_id: "main",

                entry_point_path: "main.py",
            },

            environment: environment.approved.identity(),

            resource_profile_id: RESOURCE_PROFILE_ID,

            policy_version: POLICY_VERSION,

            limits: STANDARD_SCRIPT_LIMITS,

            parameters: &parameters,

            datasets: &[],

            required_capabilities: &REQUIRED_CAPABILITIES,
        },
        &environment.approved,
        &workspace,
    )
    .unwrap();

    println!("PASS immutable termination fixture validated");

    // -------------------------------------------------
    // 2. Prepare the genuine source volume
    // -------------------------------------------------

    let source_plan = SourceVolumePlan::new(&specification, &environment.engine_id).unwrap();

    let cgroup_plan = AttemptCgroupPlan::new(&source_plan, CgroupDriver::CgroupFs).unwrap();

    let parent_path = cgroup_plan.kernel_parent().clone();

    println!("SOURCE_VOLUME={}", source_plan.name(),);

    println!("ATTEMPT_PARENT={}", parent_path.as_str(),);

    let mut source =
        OwnedSourcePreparation::new(source_plan, &environment.provisioner_image_id).unwrap();

    source
        .prepare(
            transport,
            &metadata_bytes,
            &archive_bytes,
            Instant::now() + PREPARATION_BUDGET,
        )
        .await
        .unwrap();

    assert_eq!(source.phase(), SourcePreparationPhase::Prepared,);

    assert!(!source.requires_reconciliation());

    let receipt = source
        .receipt()
        .expect("Missing genuine trusted staging receipt");

    println!("PASS genuine immutable source prepared");

    // -------------------------------------------------
    // 3. Construct the actual execution supervisor
    // -------------------------------------------------

    let execution_plan = SourceVolumePlan::new(&specification, &environment.engine_id).unwrap();

    let mut supervisor = OwnedReferenceSupervisor::new(CreationRequest {
        specification: &specification,

        approved_environment: &environment.approved,

        expected_base_reference: &environment.base_reference,

        source_plan: execution_plan,

        staging_receipt: receipt,
    })
    .unwrap();

    let cancellation = AtomicBool::new(false);

    let (sender, receiver) = oneshot::channel::<String>();

    let execution_deadline = Instant::now() + EXECUTION_BUDGET;

    let cleanup_deadline = execution_deadline + case.post_execution_budget();

    // Require workload readiness before the final
    // five seconds of the researcher execution budget.
    let readiness_deadline = execution_deadline - Duration::from_secs(5);

    // -------------------------------------------------
    // 4. Run supervision and independent observation
    // -------------------------------------------------

    let execution = supervisor.run_with_prepared_observer(
        transport,
        0,
        &cancellation,
        execution_deadline,
        cleanup_deadline,
        move |lifecycle| {
            if let Some(identity) = lifecycle.sandbox() {
                let _ = sender.send(identity.runtime_id().to_owned());
            }
        },
    );

    let observation = observe_workload_population(
        &cgroup_plan,
        receiver,
        &cancellation,
        case.cancel_when_ready(),
        readiness_deadline,
    );

    // Do not abandon the execution future when
    // cancellation is requested or observation fails.
    //
    // The actual supervisor must retain ownership
    // until its cleanup protocol completes.
    let (execution_result, observed_tasks) = tokio::join!(execution, observation,);

    let exit = execution_result.unwrap_or_else(|error| {
        panic!("Native termination failed for {}: {error:?}", case.name(),)
    });

    assert!(
        observed_tasks >= 3,
        "Actual researcher workload was not independently observed",
    );

    assert_eq!(
        cancellation.load(Ordering::Acquire),
        case.cancel_when_ready(),
    );

    println!("PASS genuine Python workload and descendants observed");

    // -------------------------------------------------
    // 5. Verify the final termination classification
    // -------------------------------------------------

    let lifecycle = supervisor.lifecycle();

    assert_eq!(lifecycle.phase(), SandboxPhase::Removed,);

    assert_eq!(lifecycle.stop_reason(), Some(case.expected_reason()),);

    assert_eq!(lifecycle.exit_code(), Some(exit.exit_code),);

    assert_eq!(exit.exit_code, case.expected_exit_code(),);

    assert!(!exit.oom_killed);

    assert!(lifecycle.launch_requested());

    assert!(lifecycle.launch_observed());

    assert_eq!(
        lifecycle.quiescence(),
        Some(QuiescenceEvidence::AllProcessesStopped,),
    );

    assert!(!supervisor.requires_reconciliation());

    let binding = supervisor
        .attempt()
        .runtime_binding()
        .expect("Missing retained runtime binding");

    let watchdog = binding
        .watchdog_report()
        .expect("Missing native watchdog report");

    assert!(binding.watchdog_failure().is_none());

    assert_eq!(
        watchdog.final_report.stop_reason,
        Some(case.expected_reason()),
    );

    let termination = binding
        .termination_report()
        .expect("Missing owned termination report");

    assert_eq!(termination.stop_reason, case.expected_reason(),);

    assert_eq!(termination.exit.exit_code, exit.exit_code,);

    assert_eq!(termination.exit.oom_killed, exit.oom_killed,);

    println!("STOP_REASON={:?}", termination.stop_reason,);

    println!("GRACEFUL_STOP={:?}", termination.graceful_stop,);

    println!("NATIVE_KILL={:?}", termination.native_kill,);

    println!("PYTHON_EXIT_CODE={}", exit.exit_code,);

    println!("PASS original stop reason retained");

    // -------------------------------------------------
    // 6. Verify scenario-specific termination evidence
    // -------------------------------------------------

    match case {
        TerminationCase::GracefulCancellation => {
            assert_eq!(termination.graceful_stop, GracefulStopState::Acknowledged,);

            assert_eq!(termination.native_kill, TreeKillState::NotRequested,);

            println!("PASS graceful cancellation without native kill");
        }

        TerminationCase::ResistantDeadline => {
            // Docker's fixed stop timeout may
            // enforce SIGKILL itself.
            //
            // If its acknowledgement is uncertain,
            // native escalation remains permitted.
            assert_ne!(termination.graceful_stop, GracefulStopState::NotAttempted,);

            assert_ne!(termination.native_kill, TreeKillState::Uncertain,);

            println!("PASS SIGTERM-resistant workload forcibly terminated");
        }

        TerminationCase::DirectNativeDeadline => {
            // Ten seconds of post-execution budget
            // gives a five-second termination reserve.
            //
            // At the execution deadline, the graceful
            // budget policy must skip Docker stop.
            assert_eq!(termination.graceful_stop, GracefulStopState::NotAttempted,);

            assert_eq!(termination.native_kill, TreeKillState::Acknowledged,);

            println!("PASS direct native escalation without Docker stop");
        }
    }

    println!("PASS whole-sandbox quiescence and verified removal");

    // -------------------------------------------------
    // 7. Independently verify native cgroup absence
    // -------------------------------------------------

    let native_path = PathBuf::from(format!("/sys/fs/cgroup{}", parent_path.as_str(),));

    let error =
        fs::symlink_metadata(&native_path).expect_err("Original attempt cgroup remains present");

    assert_eq!(error.kind(), std::io::ErrorKind::NotFound,);

    println!("PASS independent native cgroup absence");

    // -------------------------------------------------
    // 8. Verify source preservation and dispose source
    // -------------------------------------------------

    let preservation = supervisor
        .source_preservation()
        .expect("Missing independently verified source preservation");

    assert_eq!(preservation.plan().name(), source.plan().name(),);

    assert_eq!(
        preservation.plan().archive_digest(),
        source.plan().archive_digest(),
    );

    assert_eq!(preservation.plan().attempt(), source.plan().attempt(),);

    println!("PASS original source volume preserved");

    // This low-level acceptance owns its source
    // preparation independently. Reuse the existing
    // trusted verified disposal operation only after
    // the supervisor has established Removed.
    dispose_verified_prepared_volume(
        transport,
        source.plan(),
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();

    println!("PASS verified source volume disposal");

    println!("M05_E63C1_TERMINATION_CASE_OK={}", case.name(),);
}

// -----------------------------------------------------
// Fixture regression tests
// -----------------------------------------------------

#[test]
fn validates_generated_termination_source_archives() {
    for script in [GRACEFUL_SCRIPT, RESISTANT_SCRIPT] {
        let (metadata_bytes, archive_bytes) = build_source_fixture(script);

        let metadata = ArchiveMetadata::from_json(&metadata_bytes).unwrap();

        let archive = validate_source_archive(&archive_bytes, &metadata).unwrap();

        assert_eq!(archive.entry_count(), 2,);

        assert_eq!(archive.entry("source/main.py"), Some(script.as_bytes()),);

        let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

        validate_workspace_paths(&hierarchy).unwrap();
    }
}

#[test]
fn generated_termination_fixtures_are_deterministic() {
    let first = build_source_fixture(GRACEFUL_SCRIPT);

    let second = build_source_fixture(GRACEFUL_SCRIPT);

    let resistant = build_source_fixture(RESISTANT_SCRIPT);

    assert_eq!(first, second);

    assert_ne!(first, resistant);
}

// -----------------------------------------------------
// Native administrative acceptance entry point
// -----------------------------------------------------

#[tokio::test]
#[ignore = "requires trusted Docker engine, host PID namespace and writable cgroup hierarchy"]
async fn terminates_real_isolated_python_workloads() {
    let environment = AcceptanceEnvironment::from_environment();

    let config_directory = environment.create_configuration_directory();

    let transport = DockerTransport::new(
        PathBuf::from("/usr/local/bin/docker"),
        config_directory.clone(),
    )
    .unwrap();

    let engine = verify_engine(
        &transport,
        &environment.engine_id,
        Instant::now() + Duration::from_secs(10),
    )
    .await
    .unwrap();

    assert_eq!(engine.cgroup_driver(), CgroupDriver::CgroupFs.as_str(),);

    assert!(
        PathBuf::from("/sys/fs/cgroup/quantdesk/m05",).is_dir(),
        "Missing administrator-provisioned attempt hierarchy",
    );

    println!("PASS trusted native termination infrastructure");

    for case in [
        TerminationCase::GracefulCancellation,
        TerminationCase::ResistantDeadline,
        TerminationCase::DirectNativeDeadline,
    ] {
        run_termination_case(&transport, &environment, case).await;
    }

    fs::remove_dir(config_directory).unwrap();

    println!("M05_E63C1_NATIVE_TERMINATION_ACCEPTANCE_OK");
}
// Remaining Phase E6 acceptance suites, sharing the validated test fixtures.
mod e6_remaining;

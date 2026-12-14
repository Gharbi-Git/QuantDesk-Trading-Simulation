//! E6.3c.2, E6.4d and E6.5 — Native acceptance tests.
//! Each ignored entry point is invoked separately on the trusted test host.
//! The existing E6.3c.1 fixtures and readiness proof are reused unchanged.

use super::*;
use crate::runtime::cgroup_resources::ResourceCounters;
use crate::runtime::docker_start::ReferenceExit;
use crate::runtime::docker_transport::recovery::{
    RecoveryRequest, discover_attempt, reconcile_attempt,
};
use crate::runtime::owned_reference_attempt::OwnedAttemptError;
use crate::runtime::owned_reference_supervisor::ReferenceSupervisionError;
use crate::runtime::owned_termination::{TerminationError, TerminationFault};
use crate::runtime::reconciliation::{
    ParentState, ProcessState, RecoveryAuthority, RecoveryDecision, RecoveryGrant,
};
use crate::runtime::reference_binding::RuntimeBindingError;

const RECOVERY_BUDGET: Duration = Duration::from_secs(90);

struct Fixture {
    metadata: Vec<u8>,
    archive: Vec<u8>,
    specification: SandboxSpecification,
}
impl Fixture {
    fn new(environment: &AcceptanceEnvironment, name: &str, script: &str) -> Self {
        let (metadata, archive) = build_source_fixture(script);
        let specification = {
            let meta = ArchiveMetadata::from_json(&metadata).unwrap();
            let validated = validate_source_archive(&archive, &meta).unwrap();
            let hierarchy = validate_workspace_hierarchy(&validated).unwrap();
            let workspace = validate_workspace_paths(&hierarchy).unwrap();
            SandboxSpecification::new(
                LaunchRequest {
                    attempt: AttemptIdentity::new(
                        &format!("e6-{}-{name}", environment.run_id),
                        "attempt-001",
                        "worker-linux-acceptance",
                        1,
                    )
                    .unwrap(),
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
                    parameters: &json!({}),
                    datasets: &[],
                    required_capabilities: &REQUIRED_CAPABILITIES,
                },
                &environment.approved,
                &workspace,
            )
            .unwrap()
        };
        Self {
            metadata,
            archive,
            specification,
        }
    }
    fn plan(&self, environment: &AcceptanceEnvironment) -> SourceVolumePlan {
        SourceVolumePlan::new(&self.specification, &environment.engine_id).unwrap()
    }
    fn recovery<'a>(&'a self, environment: &'a AcceptanceEnvironment) -> RecoveryRequest<'a> {
        RecoveryRequest {
            specification: &self.specification,
            approved_environment: &environment.approved,
            expected_base_reference: &environment.base_reference,
            provisioner_image_id: &environment.provisioner_image_id,
            engine_id: &environment.engine_id,
            owner_uid: 0,
        }
    }
    fn grant(
        &self,
        environment: &AcceptanceEnvironment,
        deadline: Instant,
        dispose: bool,
    ) -> RecoveryAuthority {
        RecoveryAuthority::Abandoned(RecoveryGrant::new(
            self.specification.attempt().clone(),
            environment.engine_id.clone(),
            deadline,
            dispose,
        ))
    }
    async fn prepare(
        &self,
        transport: &DockerTransport,
        environment: &AcceptanceEnvironment,
    ) -> OwnedSourcePreparation {
        let plan = self.plan(environment);
        println!("SOURCE_VOLUME={}", plan.name());
        println!(
            "ATTEMPT_PARENT={}",
            AttemptCgroupPlan::new(&plan, CgroupDriver::CgroupFs)
                .unwrap()
                .kernel_parent()
                .as_str()
        );
        let mut source =
            OwnedSourcePreparation::new(plan, &environment.provisioner_image_id).unwrap();
        source
            .prepare(
                transport,
                &self.metadata,
                &self.archive,
                Instant::now() + PREPARATION_BUDGET,
            )
            .await
            .unwrap();
        assert_eq!(source.phase(), SourcePreparationPhase::Prepared);
        source
    }
    fn supervisor<'a>(
        &'a self,
        environment: &'a AcceptanceEnvironment,
        source: &'a OwnedSourcePreparation,
    ) -> OwnedReferenceSupervisor<'a> {
        OwnedReferenceSupervisor::new(CreationRequest {
            specification: &self.specification,
            approved_environment: &environment.approved,
            expected_base_reference: &environment.base_reference,
            source_plan: self.plan(environment),
            staging_receipt: source.receipt().unwrap(),
        })
        .unwrap()
    }
}

async fn setup() -> (AcceptanceEnvironment, PathBuf, DockerTransport) {
    let environment = AcceptanceEnvironment::from_environment();
    let directory = environment.create_configuration_directory();
    let transport =
        DockerTransport::new(PathBuf::from("/usr/local/bin/docker"), directory.clone()).unwrap();
    let engine = verify_engine(
        &transport,
        &environment.engine_id,
        Instant::now() + Duration::from_secs(10),
    )
    .await
    .unwrap();
    assert_eq!(engine.cgroup_driver(), CgroupDriver::CgroupFs.as_str());
    assert!(PathBuf::from("/sys/fs/cgroup/quantdesk/m05").is_dir());
    (environment, directory, transport)
}

// E6.3c.2: faults are injected after real release/stop intent. The failure
// paths do not manufacture terminal evidence. A separately authorized local
// recovery operation cleans the test resources after inspection.
async fn failure_case(
    transport: &DockerTransport,
    environment: &AcceptanceEnvironment,
    fault: TerminationFault,
    name: &str,
) {
    println!("FAILURE_CASE={name}");
    let fixture = Fixture::new(environment, name, RESISTANT_SCRIPT);
    let source = fixture.prepare(transport, environment).await;
    let mut supervisor = fixture.supervisor(environment, &source);
    let cgroup = AttemptCgroupPlan::new(source.plan(), CgroupDriver::CgroupFs).unwrap();
    let cancellation = AtomicBool::new(false);
    let (sender, receiver) = oneshot::channel();
    let execution_deadline = Instant::now() + EXECUTION_BUDGET;
    let cancel_early = fault == TerminationFault::ExpiredBudget;
    let expected_reason = if cancel_early {
        StopReason::UserCancelled
    } else {
        StopReason::DeadlineExceeded
    };
    fault.set(transport);
    let (result, observed) = tokio::join!(
        supervisor.run_with_prepared_observer(
            transport,
            0,
            &cancellation,
            execution_deadline,
            execution_deadline + SHORT_POST_EXECUTION_BUDGET,
            move |lifecycle| {
                let _ = sender.send(lifecycle.sandbox().unwrap().runtime_id().to_owned());
            }
        ),
        observe_workload_population(
            &cgroup,
            receiver,
            &cancellation,
            cancel_early,
            execution_deadline - Duration::from_secs(5)
        ),
    );
    TerminationFault::None.set(transport);
    assert!(
        observed >= 3,
        "Fault injection did not reach a real released workload"
    );
    let error = result.expect_err("Termination failure must not return success");
    match error {
        ReferenceSupervisionError::Operation {
            error: OwnedAttemptError::RuntimeBinding(RuntimeBindingError::Termination(error)),
            ..
        } => match fault {
            TerminationFault::ExpiredBudget => {
                assert!(matches!(*error, TerminationError::DeadlineElapsed))
            }
            TerminationFault::TerminalInspectionUnavailable => assert!(matches!(
                *error,
                TerminationError::Observation(RuntimeBindingError::TransportFailed)
            )),
            TerminationFault::UncertainNativeAcknowledgement => assert!(matches!(
                *error,
                TerminationError::Parent(
                    crate::runtime::cgroup_observer::ParentError::KillUncertain(_)
                )
            )),
            TerminationFault::None | TerminationFault::CrashAfterVerifiedRelease => {
                panic!("No termination fault configured")
            }
        },
        other => panic!("Unexpected failure: {other:?}"),
    }
    assert_eq!(
        supervisor.lifecycle().phase(),
        SandboxPhase::ReconciliationRequired
    );
    assert_eq!(supervisor.lifecycle().stop_reason(), Some(expected_reason));
    assert!(supervisor.requires_reconciliation());
    assert!(supervisor.lifecycle().quiescence().is_none());
    assert!(supervisor.source_preservation().is_none());
    let binding = supervisor
        .attempt()
        .runtime_binding()
        .expect("Retained launch binding");
    assert!(binding.termination_report().is_none());
    assert!(binding.watchdog_report().is_some());
    let expected_kill = match fault {
        TerminationFault::ExpiredBudget => TreeKillState::NotRequested,
        TerminationFault::TerminalInspectionUnavailable => TreeKillState::Acknowledged,
        TerminationFault::UncertainNativeAcknowledgement => TreeKillState::Uncertain,
        TerminationFault::None | TerminationFault::CrashAfterVerifiedRelease => unreachable!(),
    };
    assert_eq!(supervisor.attempt().tree_kill_state(), Some(expected_kill));
    if fault == TerminationFault::UncertainNativeAcknowledgement {
        supervisor.assert_uncertain_kill_guards();
        println!("PASS uncertain native kill prohibits repeat mutation and normal removal");
    }
    let repeated_run = supervisor
        .run(
            transport,
            0,
            &cancellation,
            Instant::now() + Duration::from_secs(10),
            Instant::now() + Duration::from_secs(20),
        )
        .await;
    assert!(matches!(
        repeated_run,
        Err(ReferenceSupervisionError::AlreadyInvoked)
    ));

    let original_id = supervisor
        .attempt()
        .creation()
        .unwrap()
        .identity()
        .runtime_id()
        .to_owned();
    println!("RETAINED_CONTAINER={original_id}");
    println!("PASS failure preserves original stop reason and owned evidence");
    // The test owns all daemon operations; the injected failures occur only
    // after the synchronous kernel write (or before any mutation). No real
    // ambiguous in-flight daemon command is abandoned here.
    drop(supervisor);
    let deadline = Instant::now() + RECOVERY_BUDGET;
    let request = fixture.recovery(environment);
    let before = discover_attempt(transport, request, deadline)
        .await
        .unwrap();
    assert_eq!(before.execution.as_ref().unwrap().id, original_id);
    assert!(before.state.source_present);
    let active = reconcile_attempt(transport, request, RecoveryAuthority::Active, deadline)
        .await
        .unwrap();
    assert_eq!(active.decision, RecoveryDecision::LeaveActive);
    assert!(active.removed_containers.is_empty());
    let unknown = reconcile_attempt(transport, request, RecoveryAuthority::Unavailable, deadline)
        .await
        .unwrap();
    assert_eq!(unknown.decision, RecoveryDecision::Defer);
    let stale = AttemptIdentity::new(
        fixture.specification.attempt().execution_id(),
        "attempt-001",
        "worker-linux-acceptance",
        2,
    )
    .unwrap();
    let stale_grant = RecoveryAuthority::Abandoned(RecoveryGrant::new(
        stale,
        environment.engine_id.clone(),
        deadline,
        true,
    ));
    assert!(
        reconcile_attempt(transport, request, stale_grant, deadline)
            .await
            .is_err()
    );
    let report = reconcile_attempt(
        transport,
        request,
        fixture.grant(environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(report.decision, RecoveryDecision::Recover);
    assert_eq!(report.after.state.execution, ProcessState::Absent);
    assert_eq!(report.after.state.parent, ParentState::Absent);
    assert!(!report.after.state.source_present);
    assert!(report.source_disposed);
    assert_eq!(report.removed_containers, vec![original_id]);
    if cancel_early {
        assert!(report.native_kill_acknowledged);
    }
    println!("PASS separately authorized recovery after termination failure");
    let repeated = reconcile_attempt(
        transport,
        request,
        fixture.grant(environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(repeated.decision, RecoveryDecision::AlreadyReconciled);
    assert!(repeated.removed_containers.is_empty());
    println!("M05_E63C2_CASE_OK={name}");
}

#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access"]
async fn termination_failures_require_reconciliation() {
    let (environment, directory, transport) = setup().await;
    for (fault, name) in [
        (TerminationFault::ExpiredBudget, "expired-budget"),
        (
            TerminationFault::TerminalInspectionUnavailable,
            "inspection-unavailable",
        ),
        (
            TerminationFault::UncertainNativeAcknowledgement,
            "uncertain-kill",
        ),
    ] {
        failure_case(&transport, &environment, fault, name).await;
    }
    fs::remove_dir(directory).unwrap();
    println!("M05_E63C2_FAILURE_ACCEPTANCE_OK");
}

#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access"]
async fn recovers_abandoned_preparation_and_parent() {
    use crate::runtime::cgroup_observer::AttemptParent;
    use crate::runtime::docker_transport::owned_source_preparation::{
        HelperMode, call, create_helper_arguments, create_volume,
    };
    let (environment, directory, transport) = setup().await;
    // Model loss of the in-memory preparation owner at a real allocation
    // boundary. The stage helper is created but never authorized to start.
    let fixture = Fixture::new(&environment, "abandoned-helper", GRACEFUL_SCRIPT);
    let source = fixture.plan(&environment);
    let deadline = Instant::now() + RECOVERY_BUDGET;
    create_volume(&transport, &source, deadline).await.unwrap();
    let args = create_helper_arguments(
        &source,
        &environment.provisioner_image_id,
        HelperMode::Stage,
    )
    .unwrap();
    let output = call(&transport, &args, None, deadline).await.unwrap();
    let helper_id = std::str::from_utf8(output.stdout())
        .unwrap()
        .trim()
        .to_owned();
    println!("ABANDONED_HELPER={helper_id}");
    let request = fixture.recovery(&environment);
    let inventory = discover_attempt(&transport, request, deadline)
        .await
        .unwrap();
    assert_eq!(inventory.state.stage, ProcessState::Created);
    assert!(inventory.state.source_present);
    let retained = reconcile_attempt(
        &transport,
        request,
        fixture.grant(&environment, deadline, false),
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(retained.removed_containers, vec![helper_id]);
    assert!(retained.after.state.source_present);
    assert!(!retained.source_disposed);
    let disposed = reconcile_attempt(
        &transport,
        request,
        fixture.grant(&environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert!(disposed.source_disposed);
    assert!(!disposed.after.state.source_present);
    println!("PASS abandoned source helper recovered with explicit source disposition");
    // Parent allocated before Docker create, then original owner is dropped.
    let orphan = Fixture::new(&environment, "orphan-parent", GRACEFUL_SCRIPT);
    let source = orphan.plan(&environment);
    let plan = AttemptCgroupPlan::new(&source, CgroupDriver::CgroupFs).unwrap();
    let parent = AttemptParent::provision(&plan, 0).unwrap();
    drop(parent);
    let deadline = Instant::now() + RECOVERY_BUDGET;
    let request = orphan.recovery(&environment);
    let before = discover_attempt(&transport, request, deadline)
        .await
        .unwrap();
    assert_eq!(before.state.parent, ParentState::Empty);
    let recovered = reconcile_attempt(
        &transport,
        request,
        orphan.grant(&environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(recovered.after.state.parent, ParentState::Absent);
    assert!(!recovered.native_kill_acknowledged);
    let repeated = reconcile_attempt(
        &transport,
        request,
        orphan.grant(&environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(repeated.decision, RecoveryDecision::AlreadyReconciled);
    println!("PASS abandoned empty parent recovered idempotently");

    // A deliberately mislabelled unstarted test container must not be
    // treated as an owned execution merely because its name matches.
    let conflict = Fixture::new(&environment, "conflicting-name", GRACEFUL_SCRIPT);
    let conflict_source = conflict.plan(&environment);
    let name = crate::runtime::docker_container::expected_container_name(&conflict_source);
    let deadline = Instant::now() + RECOVERY_BUDGET;
    let args = [
        "container",
        "create",
        "--pull=never",
        "--network=none",
        "--read-only",
        "--cap-drop=ALL",
        "--security-opt=no-new-privileges=true",
        "--name",
        &name,
        &environment.provisioner_image_id,
    ]
    .into_iter()
    .map(str::to_owned)
    .collect::<Vec<_>>();
    let output = call(&transport, &args, None, deadline).await.unwrap();
    let id = std::str::from_utf8(output.stdout())
        .unwrap()
        .trim()
        .to_owned();
    println!("CONFLICT_TEST_CONTAINER={id}");
    let request = conflict.recovery(&environment);
    assert!(
        discover_attempt(&transport, request, deadline)
            .await
            .is_err()
    );
    assert!(
        reconcile_attempt(
            &transport,
            request,
            conflict.grant(&environment, deadline, true),
            deadline
        )
        .await
        .is_err()
    );
    // This container was created directly by this administrative test, not
    // discovered through reconciliation. Its exact ID is retained locally.
    let listed = call(
        &transport,
        &[
            "container".to_owned(),
            "ls".to_owned(),
            "--all".to_owned(),
            "--no-trunc".to_owned(),
            "--quiet".to_owned(),
            "--filter".to_owned(),
            format!("id={id}"),
        ],
        None,
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(std::str::from_utf8(listed.stdout()).unwrap().trim(), id);
    let removed = call(
        &transport,
        &["container".to_owned(), "rm".to_owned(), id.clone()],
        None,
        deadline,
    )
    .await
    .unwrap();
    crate::runtime::docker_inspection::verify_container_removal_response(removed.stdout(), &id)
        .unwrap();
    println!("PASS mismatched ownership rejected without recovery mutation");
    fs::remove_dir(directory).unwrap();
    println!("M05_E64_NATIVE_RECOVERY_OK");
}

// E6.5a/b — Bounded workloads use only the existing sandbox contract.
const CPU_SCRIPT: &str = r#"
import subprocess, sys, time
code = 'import time; end=time.monotonic()+5; x=0\nwhile time.monotonic()<end: x+=1'
children = [subprocess.Popen([sys.executable, '-c', code]) for _ in range(2)]
assert all(child.wait(timeout=15) == 0 for child in children)
time.sleep(1.5)
"#;
const OOM_SCRIPT: &str = r#"
import time
blocks = []
for _ in range(18):
    block = bytearray(64 * 1024 * 1024)
    for i in range(0, len(block), 4096):
        block[i] = 1
    blocks.append(block)
    time.sleep(0.05)
raise AssertionError('expected kernel memory enforcement')
"#;
const PID_SCRIPT: &str = r#"
import errno, subprocess, sys, time
children = []
limited = False
try:
    for _ in range(40):
        try:
            children.append(subprocess.Popen([sys.executable, '-c', 'import time; time.sleep(20)']))
        except OSError as error:
            assert error.errno == errno.EAGAIN, error
            limited = True
            break
    assert limited and 0 < len(children) < 32, len(children)
    time.sleep(2)
finally:
    for child in children:
        if child.poll() is None:
            child.terminate()
    for child in children:
        child.wait(timeout=5)
time.sleep(1)
"#;
const FILESYSTEM_SCRIPT: &str = r#"
import errno, os, socket
assert os.getuid() == 65532 and os.getgid() == 65532
status = dict(line.split(':', 1) for line in open('/proc/self/status') if ':' in line)
assert int(status['CapEff'].strip(), 16) == 0
assert int(status['NoNewPrivs'].strip()) == 1
assert not os.path.exists('/var/run/docker.sock')
assert set(os.listdir('/sys/class/net')) <= {'lo'}
try:
    connection = socket.create_connection(('192.0.2.1', 9), timeout=0.5)
except OSError:
    pass
else:
    connection.close()
    raise AssertionError('unexpected network access')
for path in ['/workspace/main.py', '/quantdesk-forbidden-write']:
    try:
        with open(path, 'ab') as handle:
            handle.write(b'forbidden')
    except OSError as error:
        assert error.errno in (errno.EROFS, errno.EACCES, errno.EPERM)
    else:
        raise AssertionError('unexpected writable path: ' + path)
for root, mib, inodes in [('/outputs', 64, 256), ('/scratch', 128, 512)]:
    fs = os.statvfs(root)
    assert fs.f_blocks * fs.f_frsize <= mib * 1024 * 1024
    assert 0 < fs.f_files <= inodes
    path = root + '/budget-test'
    limited = False
    try:
        with open(path, 'wb', buffering=0) as handle:
            block = bytes(1024 * 1024)
            for _ in range(mib + 1):
                handle.write(block)
    except OSError as error:
        assert error.errno == errno.ENOSPC, error
        limited = True
    finally:
        if os.path.exists(path):
            os.unlink(path)
    assert limited, 'byte quota not enforced'
    created = []
    limited = False
    try:
        for index in range(inodes + 1):
            path = root + '/inode-' + str(index)
            with open(path, 'xb'):
                pass
            created.append(path)
    except OSError as error:
        assert error.errno == errno.ENOSPC, error
        limited = True
    finally:
        for path in created:
            os.unlink(path)
    assert limited and len(created) < inodes, 'inode quota not enforced'
"#;
// Separate explicit gate: per-directory limits do not establish an aggregate
// writable-file cap if another writable tmpfs (notably /dev/shm) exists.
const AGGREGATE_FILES_SCRIPT: &str = r#"
import os
roots = ['/outputs', '/scratch', '/dev/shm', '/dev/mqueue']
seen = set()
bytes_total = 0
files_total = 0
for root in roots:
    if not os.path.isdir(root) or not os.access(root, os.W_OK):
        continue
    device = os.stat(root).st_dev
    if device in seen:
        continue
    seen.add(device)
    stats = os.statvfs(root)
    assert stats.f_files > 0, 'unbounded/unknown inode limit at ' + root
    files_total += stats.f_files
    bytes_total += stats.f_blocks * stats.f_frsize
assert bytes_total <= 256 * 1024 * 1024, bytes_total
assert files_total <= 1024, files_total
"#;

#[derive(Debug)]
struct ResourceEvidence {
    exit: ReferenceExit,
    reason: Option<StopReason>,
    baseline: ResourceCounters,
    last: ResourceCounters,
}
async fn resource_case(
    transport: &DockerTransport,
    environment: &AcceptanceEnvironment,
    name: &str,
    script: &str,
) -> ResourceEvidence {
    println!("RESOURCE_CASE={name}");
    let fixture = Fixture::new(environment, name, script);
    let source = fixture.prepare(transport, environment).await;
    let mut supervisor = fixture.supervisor(environment, &source);
    let cancel = AtomicBool::new(false);
    let execution_deadline = Instant::now() + Duration::from_secs(45);
    let exit = supervisor
        .run(
            transport,
            0,
            &cancel,
            execution_deadline,
            execution_deadline + Duration::from_secs(60),
        )
        .await
        .unwrap();
    assert_eq!(supervisor.lifecycle().phase(), SandboxPhase::Removed);
    assert_eq!(
        supervisor.lifecycle().quiescence(),
        Some(QuiescenceEvidence::AllProcessesStopped)
    );
    assert!(!supervisor.requires_reconciliation());
    let binding = supervisor.attempt().runtime_binding().unwrap();
    assert!(binding.watchdog_failure().is_none());
    let report = binding.watchdog_report().unwrap();
    let result = ResourceEvidence {
        exit,
        reason: supervisor.lifecycle().stop_reason(),
        baseline: report.baseline.counters,
        last: report.final_report.last_snapshot.unwrap().counters,
    };
    assert!(result.last.memory_current_bytes <= STANDARD_SCRIPT_LIMITS.memory_bytes);
    assert!(result.last.pids_current <= u64::from(STANDARD_SCRIPT_LIMITS.max_processes));
    assert!(result.last.cpu.usage_usec >= result.baseline.cpu.usage_usec);
    assert!(supervisor.source_preservation().is_some());
    dispose_verified_prepared_volume(
        transport,
        source.plan(),
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();
    println!("RESOURCE_EVIDENCE={result:?}");
    result
}
fn require_normal(evidence: &ResourceEvidence) {
    assert_eq!(evidence.exit.exit_code, 0);
    assert!(!evidence.exit.oom_killed);
    assert_eq!(evidence.reason, None);
}

#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access; bounded CPU and memory load"]
async fn enforces_cpu_and_memory_limits() {
    let (environment, directory, transport) = setup().await;
    let cpu = resource_case(&transport, &environment, "cpu", CPU_SCRIPT).await;
    require_normal(&cpu);
    assert!(cpu.last.cpu.nr_throttled.unwrap() > cpu.baseline.cpu.nr_throttled.unwrap());
    assert!(cpu.last.cpu.throttled_usec.unwrap() > cpu.baseline.cpu.throttled_usec.unwrap());
    println!("PASS CPU throttling without erroneous resource termination");
    let oom = resource_case(&transport, &environment, "memory", OOM_SCRIPT).await;
    assert_eq!(oom.reason, Some(StopReason::ResourceLimit));
    assert!(
        oom.exit.oom_killed
            || oom.last.memory_events.oom_kill > oom.baseline.memory_events.oom_kill
            || oom.last.memory_events.oom_group_kill.unwrap_or(0)
                > oom.baseline.memory_events.oom_group_kill.unwrap_or(0)
    );
    assert_ne!(oom.exit.exit_code, 0);
    fs::remove_dir(directory).unwrap();
    println!("M05_E65A_CPU_MEMORY_OK");
}

#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access"]
async fn enforces_tasks_and_declared_writable_mounts() {
    let (environment, directory, transport) = setup().await;
    let pids = resource_case(&transport, &environment, "pids", PID_SCRIPT).await;
    require_normal(&pids);
    assert!(pids.last.pids_events.max > pids.baseline.pids_events.max);
    println!("PASS native PID limit events observed");
    let filesystem = resource_case(&transport, &environment, "filesystem", FILESYSTEM_SCRIPT).await;
    require_normal(&filesystem);
    fs::remove_dir(directory).unwrap();
    println!("M05_E65B_DECLARED_MOUNTS_OK");
}

#[tokio::test]
#[ignore = "requires native Docker; exposes aggregate writable inode policy gaps"]
async fn audits_aggregate_writable_storage_policy() {
    let (environment, directory, transport) = setup().await;
    let result = resource_case(
        &transport,
        &environment,
        "aggregate-files",
        AGGREGATE_FILES_SCRIPT,
    )
    .await;
    fs::remove_dir(directory).unwrap();
    require_normal(&result);
    println!("M05_E65B_AGGREGATE_STORAGE_OK");
}

// E6.5c — Real simultaneous workloads. B is independently proved live
// after A's entire execution sandbox has been removed. Both are then cleaned.
#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access"]
async fn concurrent_sandboxes_remain_isolated() {
    let (environment, directory, transport) = setup().await;
    let a = Fixture::new(&environment, "concurrent-a", GRACEFUL_SCRIPT);
    let b = Fixture::new(&environment, "concurrent-b", GRACEFUL_SCRIPT);
    let (source_a, source_b) = tokio::join!(
        a.prepare(&transport, &environment),
        b.prepare(&transport, &environment)
    );
    let plan_a = AttemptCgroupPlan::new(source_a.plan(), CgroupDriver::CgroupFs).unwrap();
    let plan_b = AttemptCgroupPlan::new(source_b.plan(), CgroupDriver::CgroupFs).unwrap();
    assert_ne!(plan_a.kernel_parent(), plan_b.kernel_parent());
    assert_ne!(source_a.plan().name(), source_b.plan().name());
    let mut first = a.supervisor(&environment, &source_a);
    let mut second = b.supervisor(&environment, &source_b);
    let cancel_a = AtomicBool::new(false);
    let cancel_b = AtomicBool::new(false);
    let (a_sender, a_receiver) = oneshot::channel();
    let (b_sender, b_receiver) = oneshot::channel();
    let (b_id_sender, b_id_receiver) = oneshot::channel();
    let (a_done_sender, a_done_receiver) = oneshot::channel();
    let deadline = Instant::now() + Duration::from_secs(55);
    let cleanup = deadline + Duration::from_secs(60);
    let ready_deadline = deadline - Duration::from_secs(20);
    let first_run = async {
        let result = first
            .run_with_prepared_observer(
                &transport,
                0,
                &cancel_a,
                deadline,
                cleanup,
                move |lifecycle| {
                    let _ = a_sender.send(lifecycle.sandbox().unwrap().runtime_id().to_owned());
                },
            )
            .await;
        let removed = result.is_ok() && first.lifecycle().phase() == SandboxPhase::Removed;
        let _ = a_done_sender.send(removed);
        result
    };
    let second_run = second.run_with_prepared_observer(
        &transport,
        0,
        &cancel_b,
        deadline,
        cleanup,
        move |lifecycle| {
            let id = lifecycle.sandbox().unwrap().runtime_id().to_owned();
            let _ = b_id_sender.send(id.clone());
            let _ = b_sender.send(id);
        },
    );
    let coordinator = async {
        let (ready_a, ready_b) = tokio::join!(
            observe_workload_population(&plan_a, a_receiver, &cancel_a, false, ready_deadline),
            observe_workload_population(&plan_b, b_receiver, &cancel_b, false, ready_deadline),
        );
        if ready_a < 3 || ready_b < 3 {
            cancel_a.store(true, Ordering::Release);
            cancel_b.store(true, Ordering::Release);
            return false;
        }
        let Ok(id) = b_id_receiver.await else {
            cancel_a.store(true, Ordering::Release);
            cancel_b.store(true, Ordering::Release);
            return false;
        };
        let b_path = plan_b.expected_container_path(&id).unwrap();
        let overlapping = count_researcher_children(&b_path) == 2;
        cancel_a.store(true, Ordering::Release);
        let removed = matches!(
            tokio::time::timeout_at(
                tokio::time::Instant::from_std(deadline - Duration::from_secs(5)),
                a_done_receiver
            )
            .await,
            Ok(Ok(true))
        );
        let still_running = count_researcher_children(&b_path) == 2;
        // B must be alive after A removal, before receiving its own cancel.
        cancel_b.store(true, Ordering::Release);
        overlapping && removed && still_running
    };
    let (exit_a, exit_b, isolated) = tokio::join!(first_run, second_run, coordinator);
    let exit_a = exit_a.unwrap();
    let exit_b = exit_b.unwrap();
    for (supervisor, exit) in [(&first, exit_a), (&second, exit_b)] {
        assert_eq!(supervisor.lifecycle().phase(), SandboxPhase::Removed);
        assert_eq!(
            supervisor.lifecycle().stop_reason(),
            Some(StopReason::UserCancelled)
        );
        assert_eq!(exit.exit_code, 143);
        assert!(!supervisor.requires_reconciliation());
    }
    for source in [&source_a, &source_b] {
        dispose_verified_prepared_volume(
            &transport,
            source.plan(),
            Instant::now() + Duration::from_secs(30),
        )
        .await
        .unwrap();
    }
    fs::remove_dir(directory).unwrap();
    assert!(isolated, "No verified overlap or sibling survival");
    println!("M05_E65C_CONCURRENT_ISOLATION_OK");
}

// E6.4d — Real abrupt process exit in a separate test executable. The parent
// test survives, retains the immutable attempt inputs, and authorizes recovery.
// No external process, Docker daemon, or unrelated worker is killed.
#[tokio::test]
#[ignore = "private child fixture; invoked only by recovers_after_real_worker_exit"]
async fn abandoned_worker_child_fixture() {
    assert!(matches!(
        std::env::var("QUANTDESK_E64_CHILD").as_deref(),
        Ok("1")
    ));
    let environment = AcceptanceEnvironment::from_environment();
    let directory = PathBuf::from(format!("/tmp/quantdesk-e64-child-{}", environment.run_id));
    let mut builder = fs::DirBuilder::new();
    builder.mode(0o700);
    builder.create(&directory).unwrap();
    let transport =
        DockerTransport::new(PathBuf::from("/usr/local/bin/docker"), directory).unwrap();
    let fixture = Fixture::new(&environment, "worker-crash", RESISTANT_SCRIPT);
    let source = fixture.prepare(&transport, &environment).await;
    let mut supervisor = fixture.supervisor(&environment, &source);
    let cancel = AtomicBool::new(false);
    let deadline = Instant::now() + EXECUTION_BUDGET;
    TerminationFault::CrashAfterVerifiedRelease.set(&transport);
    let result = supervisor
        .run(
            &transport,
            0,
            &cancel,
            deadline,
            deadline + Duration::from_secs(60),
        )
        .await;
    panic!("Worker-exit fixture unexpectedly returned: {result:?}");
}

#[tokio::test]
#[ignore = "requires native Docker and isolated child test executable"]
async fn recovers_after_real_worker_exit() {
    let (environment, directory, transport) = setup().await;
    let fixture = Fixture::new(&environment, "worker-crash", RESISTANT_SCRIPT);
    let mut child = tokio::process::Command::new(std::env::current_exe().unwrap());
    child.args(["--ignored", "--exact", "runtime::docker_transport::termination_acceptance::e6_remaining::abandoned_worker_child_fixture", "--nocapture"])
        .env("QUANTDESK_E64_CHILD", "1").kill_on_drop(true);
    let output = tokio::time::timeout(Duration::from_secs(110), child.output())
        .await
        .unwrap()
        .unwrap();
    println!("{}", String::from_utf8_lossy(&output.stdout));
    eprintln!("{}", String::from_utf8_lossy(&output.stderr));
    assert_eq!(output.status.code(), Some(73));
    assert!(
        String::from_utf8_lossy(&output.stdout)
            .contains("M05_E64_WORKER_EXIT_AFTER_VERIFIED_RELEASE")
    );
    let deadline = Instant::now() + RECOVERY_BUDGET;
    let request = fixture.recovery(&environment);
    let before = discover_attempt(&transport, request, deadline)
        .await
        .unwrap();
    assert_eq!(before.state.execution, ProcessState::Running);
    assert_eq!(before.state.parent, ParentState::Populated);
    let id = &before.execution.as_ref().unwrap().id;
    let source = fixture.plan(&environment);
    let plan = AttemptCgroupPlan::new(&source, CgroupDriver::CgroupFs).unwrap();
    let path = plan.expected_container_path(id).unwrap();
    assert_eq!(
        count_researcher_children(&path),
        2,
        "Actual researcher descendants missing after worker death"
    );
    let report = reconcile_attempt(
        &transport,
        request,
        fixture.grant(&environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert!(report.native_kill_acknowledged);
    assert_eq!(report.after.state.parent, ParentState::Absent);
    assert_eq!(report.after.state.execution, ProcessState::Absent);
    assert!(!report.after.state.source_present);
    let repeated = reconcile_attempt(
        &transport,
        request,
        fixture.grant(&environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(repeated.decision, RecoveryDecision::AlreadyReconciled);
    fs::remove_dir(PathBuf::from(format!(
        "/tmp/quantdesk-e64-child-{}",
        environment.run_id
    )))
    .unwrap();
    fs::remove_dir(directory).unwrap();
    println!("M05_E64_REAL_WORKER_EXIT_RECOVERY_OK");
}

mod e7_output_acceptance;

mod d_dependency_acceptance;

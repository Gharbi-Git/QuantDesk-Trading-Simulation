//! Native E7 acceptance. Fixed, bounded test workloads only; each attempt
//! has its own immutable source volume, fenced container and native cgroup.
use super::*;
use crate::runtime::execution_output::{
    CaptureIssue, CaptureStatus, MAX_OUTPUT_BYTES, OutputEvidence,
};
use crate::runtime::local_execution_result::LocalOutcome;

#[derive(Debug)]
struct CapturedCase {
    outcome: LocalOutcome,
    reason: Option<StopReason>,
    exit: i32,
    released: bool,
    output: OutputEvidence,
}
fn collect(supervisor: &OwnedReferenceSupervisor<'_>) -> CapturedCase {
    let result = supervisor.execution_result();
    assert!(result.sandbox_removed);
    assert!(result.source_preserved);
    assert!(!result.requires_reconciliation);
    assert_eq!(
        result.quiescence,
        Some(QuiescenceEvidence::AllProcessesStopped)
    );
    assert!(!result.watchdog_failed);
    if result.gate_release_acknowledged {
        let start = result
            .process_start_observation
            .expect("missing bootstrap start observation");
        let exit = result
            .process_exit_observation
            .expect("missing verified process exit");
        assert_eq!(start.runtime_id, exit.runtime_id);
        assert_eq!(start.pid, exit.pid);
        assert!((start.unix_seconds, start.nanoseconds) <= (exit.unix_seconds, exit.nanoseconds));
    }
    let output = result.output.expect("missing output evidence");
    assert!(output.captured_bytes() <= MAX_OUTPUT_BYTES);
    CapturedCase {
        outcome: result.outcome,
        reason: result.stop_reason,
        exit: result.process_exit_code.unwrap(),
        released: result.gate_release_acknowledged,
        output: output.clone(),
    }
}
async fn run_case(
    transport: &DockerTransport,
    environment: &AcceptanceEnvironment,
    name: &str,
    script: &str,
    seconds: u64,
) -> CapturedCase {
    println!("OUTPUT_CASE={name}");
    let fixture = Fixture::new(environment, name, script);
    let source = fixture.prepare(transport, environment).await;
    let mut supervisor = fixture.supervisor(environment, &source);
    let cancellation = AtomicBool::new(false);
    let deadline = Instant::now() + Duration::from_secs(seconds);
    supervisor
        .run(
            transport,
            0,
            &cancellation,
            deadline,
            deadline + Duration::from_secs(60),
        )
        .await
        .unwrap();
    let evidence = collect(&supervisor);
    dispose_verified_prepared_volume(
        transport,
        source.plan(),
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();
    println!("OUTPUT_EVIDENCE={evidence:?}");
    evidence
}
fn normal(e: &CapturedCase, exit: i32) {
    assert!(e.released);
    assert_eq!(e.exit, exit);
    assert_eq!(e.reason, None);
    assert_eq!(
        e.outcome,
        if exit == 0 {
            LocalOutcome::Succeeded
        } else {
            LocalOutcome::Failed
        }
    );
    assert_eq!(e.output.status(), CaptureStatus::Complete);
    assert!(e.output.stream_ended());
}
#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access"]
async fn observes_pinned_python_launch_and_initial_exit() {
    let (environment, directory, transport) = setup().await;
    let fixture = Fixture::new(&environment, "observed-python", "print('observed')\n");
    let source = fixture.prepare(&transport, &environment).await;
    let mut supervisor = fixture.supervisor(&environment, &source);
    let cancellation = AtomicBool::new(false);
    let deadline = Instant::now() + Duration::from_secs(45);
    supervisor
        .run(
            &transport,
            0,
            &cancellation,
            deadline,
            deadline + Duration::from_secs(60),
        )
        .await
        .unwrap();
    let result = supervisor.execution_result();
    assert!(result.sandbox_removed && !result.requires_reconciliation);
    assert_eq!(result.process_exit_code, Some(0));
    let start = result
        .process_start_observation
        .expect("missing pinned released argv");
    let exit = result
        .process_exit_observation
        .expect("missing verified initial exit");
    assert_eq!(start.method, "PINNED_SCRIPT_ARGV");
    assert_eq!(exit.method, "VERIFIED_INITIAL_EXIT");
    assert_eq!(start.runtime_id, exit.runtime_id);
    assert_eq!(start.pid, exit.pid);
    assert!((start.unix_seconds, start.nanoseconds) <= (exit.unix_seconds, exit.nanoseconds));
    assert_eq!(result.output.unwrap().stdout().text(), "observed\n");
    dispose_verified_prepared_volume(
        &transport,
        source.plan(),
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();
    drop(directory);
    println!("M05_P9B_PINNED_PROCESS_OBSERVATION_OK");
}

#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access"]
async fn captures_functional_output() {
    let (environment, directory, transport) = setup().await;
    let e = run_case(
        &transport,
        &environment,
        "output-immediate",
        "print('QuantDesk')\n",
        45,
    )
    .await;
    normal(&e, 0);
    assert_eq!(e.output.stdout().bytes(), b"QuantDesk\n");
    assert!(e.output.stderr().bytes().is_empty());
    let e = run_case(&transport, &environment, "output-empty", "pass\n", 45).await;
    normal(&e, 0);
    assert_eq!(e.output.observed_bytes(), 0);
    let e = run_case(
        &transport,
        &environment,
        "output-mixed",
        r#"import sys
print('one')
print('warning', file=sys.stderr)
print('two')
print('{"status":"FAILED"}<script>fake</script>')
"#,
        45,
    )
    .await;
    normal(&e, 0);
    assert_eq!(
        e.output.stdout().bytes(),
        b"one\ntwo\n{\"status\":\"FAILED\"}<script>fake</script>\n"
    );
    assert_eq!(e.output.stderr().bytes(), b"warning\n");
    let e = run_case(
        &transport,
        &environment,
        "output-unicode",
        r#"import os
os.write(1, b'\xe2\x82')
os.write(1, b'\xac\n')
print('Δ σ 你好')
os.write(2, b'\xff\x00\x1b')
"#,
        45,
    )
    .await;
    normal(&e, 0);
    assert_eq!(e.output.stdout().text(), "€\nΔ σ 你好\n");
    assert_eq!(e.output.stderr().bytes(), &[0xff, 0, 0x1b]);
    assert!(!e.output.stderr().valid_utf8());
    assert_eq!(e.output.stderr().text(), "�\0\x1b");
    let e = run_case(
        &transport,
        &environment,
        "output-exception",
        "print('before')\nraise ValueError('researcher error')\n",
        45,
    )
    .await;
    normal(&e, 1);
    assert_eq!(e.output.stdout().bytes(), b"before\n");
    assert!(
        e.output
            .stderr()
            .text()
            .contains("ValueError: researcher error")
    );
    let e = run_case(
        &transport,
        &environment,
        "output-exit",
        "import sys\nprint('nonzero')\nsys.exit(7)\n",
        45,
    )
    .await;
    normal(&e, 7);
    assert_eq!(e.output.stdout().bytes(), b"nonzero\n");
    fs::remove_dir(directory).unwrap();
    println!("M05_E75A_FUNCTIONAL_OUTPUT_OK");
}

const EXACT: &str = r#"import sys
sys.stdout.buffer.write(b'a' * 524288)
sys.stderr.buffer.write(b'b' * 524288)
"#;
const ONE_OVER: &str = r#"import sys, time
sys.stdout.buffer.write(b'a' * 524288)
sys.stderr.buffer.write(b'b' * 524289)
time.sleep(90)
"#;
const FLOOD: &str = r#"import sys, threading, time
def produce(stream, value):
    for _ in range(256):
        stream.buffer.write(value * 16384)
a = threading.Thread(target=produce, args=(sys.stdout,b'a'))
b = threading.Thread(target=produce, args=(sys.stderr,b'b'))
a.start(); b.start(); a.join(); b.join()
time.sleep(90)
"#;
const FLOOD_STDOUT: &str = r#"import sys, time
for _ in range(256):
    sys.stdout.buffer.write(b'a' * 16384)
time.sleep(90)
"#;
const FLOOD_STDERR: &str = r#"import sys, time
for _ in range(256):
    sys.stderr.buffer.write(b'b' * 16384)
time.sleep(90)
"#;
fn overflow(e: &CapturedCase) {
    assert!(e.released);
    assert_eq!(e.reason, Some(StopReason::ResourceLimit));
    assert_eq!(e.outcome, LocalOutcome::OutputLimit);
    assert!(e.output.output_stop_accepted());
    assert!(e.output.limit_exceeded());
    assert_eq!(e.output.status(), CaptureStatus::Partial);
    assert_eq!(e.output.captured_bytes(), MAX_OUTPUT_BYTES);
    assert!(e.output.observed_bytes() > MAX_OUTPUT_BYTES as u64);
    assert_ne!(e.exit, 0);
}
#[tokio::test]
#[ignore = "requires native Docker; finite controlled output load"]
async fn enforces_combined_output_budget() {
    let (environment, directory, transport) = setup().await;
    let e = run_case(&transport, &environment, "output-exact", EXACT, 45).await;
    normal(&e, 0);
    assert_eq!(e.output.captured_bytes(), MAX_OUTPUT_BYTES);
    assert_eq!(e.output.stdout().bytes().len(), MAX_OUTPUT_BYTES / 2);
    assert_eq!(e.output.stderr().bytes().len(), MAX_OUTPUT_BYTES / 2);
    assert!(e.output.stdout().bytes().iter().all(|byte| *byte == b'a'));
    assert!(e.output.stderr().bytes().iter().all(|byte| *byte == b'b'));
    let e = run_case(&transport, &environment, "output-one-over", ONE_OVER, 45).await;
    overflow(&e);
    assert_eq!(e.output.observed_bytes(), MAX_OUTPUT_BYTES as u64 + 1);
    for (name, script) in [
        ("output-flood-both", FLOOD),
        ("output-flood-stdout", FLOOD_STDOUT),
        ("output-flood-stderr", FLOOD_STDERR),
    ] {
        let e = run_case(&transport, &environment, name, script, 45).await;
        overflow(&e);
        assert!(e.output.stdout().bytes().iter().all(|byte| *byte == b'a'));
        assert!(e.output.stderr().bytes().iter().all(|byte| *byte == b'b'));
    }
    fs::remove_dir(directory).unwrap();
    println!("M05_E75B_OUTPUT_BUDGET_OK");
}

#[tokio::test]
#[ignore = "requires native Docker and cgroup access"]
async fn preserves_output_on_stops_and_collection_failure() {
    let (environment, directory, transport) = setup().await;
    let script = format!("print('before cancellation')\n{GRACEFUL_SCRIPT}");
    let fixture = Fixture::new(&environment, "output-cancel", &script);
    let source = fixture.prepare(&transport, &environment).await;
    let mut supervisor = fixture.supervisor(&environment, &source);
    let cgroup = AttemptCgroupPlan::new(source.plan(), CgroupDriver::CgroupFs).unwrap();
    let cancel = AtomicBool::new(false);
    let (sender, receiver) = oneshot::channel();
    let deadline = Instant::now() + Duration::from_secs(35);
    let (exit, ready) = tokio::join!(
        supervisor.run_with_prepared_observer(
            &transport,
            0,
            &cancel,
            deadline,
            deadline + Duration::from_secs(60),
            move |lifecycle| {
                let _ = sender.send(lifecycle.sandbox().unwrap().runtime_id().to_owned());
            }
        ),
        observe_workload_population(
            &cgroup,
            receiver,
            &cancel,
            true,
            deadline - Duration::from_secs(5)
        )
    );
    exit.unwrap();
    assert!(ready >= 3);
    let e = collect(&supervisor);
    assert_eq!(e.outcome, LocalOutcome::Cancelled);
    assert_eq!(e.reason, Some(StopReason::UserCancelled));
    assert_eq!(e.output.stdout().bytes(), b"before cancellation\n");
    dispose_verified_prepared_volume(
        &transport,
        source.plan(),
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();
    let e = run_case(
        &transport,
        &environment,
        "output-deadline",
        "import time\nprint('before deadline')\ntime.sleep(90)\n",
        20,
    )
    .await;
    assert_eq!(e.outcome, LocalOutcome::TimedOut);
    assert_eq!(e.reason, Some(StopReason::DeadlineExceeded));
    assert_eq!(e.output.stdout().bytes(), b"before deadline\n");
    let script = format!("print('before OOM')\n{OOM_SCRIPT}");
    let e = run_case(&transport, &environment, "output-oom", &script, 45).await;
    assert_eq!(e.outcome, LocalOutcome::ResourceLimit);
    assert_eq!(e.reason, Some(StopReason::ResourceLimit));
    assert_eq!(e.output.stdout().bytes(), b"before OOM\n");
    // Fault 1 prevents release; no researcher execution or fabricated output.
    transport.output_fault.store(1, Ordering::Release);
    let e = run_case(
        &transport,
        &environment,
        "output-attach-fail",
        "print('must never run')\n",
        45,
    )
    .await;
    transport.output_fault.store(0, Ordering::Release);
    assert!(!e.released);
    assert_eq!(e.outcome, LocalOutcome::InfrastructureFailure);
    assert_eq!(e.output.status(), CaptureStatus::Unavailable);
    assert_eq!(e.output.issue(), Some(CaptureIssue::AttachFailed));
    // Fault 2 closes the reader only after actual researcher output.
    transport.output_fault.store(2, Ordering::Release);
    let e = run_case(
        &transport,
        &environment,
        "output-reader-fail",
        "import time\nprint('retained')\ntime.sleep(90)\n",
        45,
    )
    .await;
    transport.output_fault.store(0, Ordering::Release);
    assert!(e.released);
    assert_eq!(e.outcome, LocalOutcome::InfrastructureFailure);
    assert_eq!(e.reason, Some(StopReason::InfrastructureFailure));
    assert_eq!(e.output.issue(), Some(CaptureIssue::Transport));
    assert_eq!(e.output.status(), CaptureStatus::Partial);
    assert!(!e.output.stdout().bytes().is_empty());
    assert!(b"retained\n".starts_with(e.output.stdout().bytes()));
    fs::remove_dir(directory).unwrap();
    println!("M05_E75B_STOP_OUTPUT_OK");
}

#[tokio::test]
#[ignore = "requires trusted native Docker and cgroup access"]
async fn concurrent_output_is_attempt_scoped() {
    let (environment, directory, transport) = setup().await;
    let script_a =
        format!("import sys\nprint('only-a')\nprint('error-a',file=sys.stderr)\n{GRACEFUL_SCRIPT}");
    let script_b =
        format!("import sys\nprint('only-b')\nprint('error-b',file=sys.stderr)\n{GRACEFUL_SCRIPT}");
    let fixture_a = Fixture::new(&environment, "output-concurrent-a", &script_a);
    let fixture_b = Fixture::new(&environment, "output-concurrent-b", &script_b);
    let (source_a, source_b) = tokio::join!(
        fixture_a.prepare(&transport, &environment),
        fixture_b.prepare(&transport, &environment)
    );
    let mut a = fixture_a.supervisor(&environment, &source_a);
    let mut b = fixture_b.supervisor(&environment, &source_b);
    let plan_a = AttemptCgroupPlan::new(source_a.plan(), CgroupDriver::CgroupFs).unwrap();
    let plan_b = AttemptCgroupPlan::new(source_b.plan(), CgroupDriver::CgroupFs).unwrap();
    let cancel_a = AtomicBool::new(false);
    let cancel_b = AtomicBool::new(false);
    let (send_a, receive_a) = oneshot::channel();
    let (send_b, receive_b) = oneshot::channel();
    let deadline = Instant::now() + Duration::from_secs(45);
    let cleanup = deadline + Duration::from_secs(60);
    let coordinator = async {
        let ready = tokio::join!(
            observe_workload_population(
                &plan_a,
                receive_a,
                &cancel_a,
                false,
                deadline - Duration::from_secs(5)
            ),
            observe_workload_population(
                &plan_b,
                receive_b,
                &cancel_b,
                false,
                deadline - Duration::from_secs(5)
            )
        );
        cancel_a.store(true, Ordering::Release);
        cancel_b.store(true, Ordering::Release);
        ready
    };
    let (exit_a, exit_b, (ready_a, ready_b)) = tokio::join!(
        a.run_with_prepared_observer(
            &transport,
            0,
            &cancel_a,
            deadline,
            cleanup,
            move |lifecycle| {
                let _ = send_a.send(lifecycle.sandbox().unwrap().runtime_id().to_owned());
            }
        ),
        b.run_with_prepared_observer(
            &transport,
            0,
            &cancel_b,
            deadline,
            cleanup,
            move |lifecycle| {
                let _ = send_b.send(lifecycle.sandbox().unwrap().runtime_id().to_owned());
            }
        ),
        coordinator
    );
    exit_a.unwrap();
    exit_b.unwrap();
    assert!(ready_a >= 3 && ready_b >= 3);
    let a = collect(&a);
    let b = collect(&b);
    assert_eq!(a.outcome, LocalOutcome::Cancelled);
    assert_eq!(b.outcome, LocalOutcome::Cancelled);
    assert_eq!(a.output.stdout().bytes(), b"only-a\n");
    assert_eq!(a.output.stderr().bytes(), b"error-a\n");
    assert_eq!(b.output.stdout().bytes(), b"only-b\n");
    assert_eq!(b.output.stderr().bytes(), b"error-b\n");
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
    println!("M05_E75B_CONCURRENT_OUTPUT_OK");
}

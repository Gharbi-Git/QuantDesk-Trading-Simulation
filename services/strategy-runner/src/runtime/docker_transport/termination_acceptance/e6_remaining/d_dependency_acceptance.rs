//! Native dependency-aware execution. The lock and receipt are mounted by the
//! trusted administrative harness, not supplied by the researcher script.
use super::*;
use crate::runtime::dependency_environment::DependencyBinding;
use crate::runtime::execution_output::CaptureStatus;
use crate::runtime::local_execution_result::LocalOutcome;

fn bind_environment(environment: &mut AcceptanceEnvironment, wrong_manifest: bool) {
    let lock = fs::read("/qd-d-lock.json").unwrap();
    let mut receipt = fs::read("/qd-d-receipt.json").unwrap();
    if wrong_manifest {
        let mut value: serde_json::Value = serde_json::from_slice(&receipt).unwrap();
        let original = value["manifestDigest"].as_str().unwrap();
        let replacement = if original.ends_with('a') { "b" } else { "a" };
        let altered = format!("{}{}", &original[..70], replacement);
        value["manifestDigest"] = json!(altered);
        receipt = serde_json::to_vec(&value).unwrap();
    }
    let binding = DependencyBinding::from_trusted_receipt(&lock, &receipt).unwrap();
    assert_eq!(binding.engine_id(), environment.engine_id);
    let mut identity = environment.approved.identity().clone();
    identity.digest = binding.digest().to_owned();
    environment.approved = ApprovedEnvironment::new(identity, environment.approved.image_id())
        .unwrap()
        .with_dependencies(binding)
        .unwrap();
}

async fn run_dependency_script(
    transport: &DockerTransport,
    environment: &AcceptanceEnvironment,
    name: &str,
    script: &str,
    expected: &str,
) {
    let fixture = Fixture::new(environment, name, script);
    let source = fixture.prepare(transport, environment).await;
    let mut supervisor = fixture.supervisor(environment, &source);
    let cancellation = AtomicBool::new(false);
    let deadline = Instant::now() + Duration::from_secs(55);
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
    let result = supervisor.execution_result();
    assert_eq!(result.outcome, LocalOutcome::Succeeded, "{result:?}");
    assert_eq!(
        result.environment_digest,
        environment.approved.identity().digest
    );
    assert_eq!(result.runtime_image_id, environment.approved.image_id());
    assert!(result.gate_release_acknowledged && result.sandbox_removed && result.source_preserved);
    assert!(!result.requires_reconciliation);
    let output = result.output.unwrap();
    assert_eq!(output.status(), CaptureStatus::Complete);
    assert_eq!(output.stdout().text(), expected);
    assert!(
        output.stderr().bytes().is_empty(),
        "{}",
        output.stderr().text()
    );
    let binding = environment.approved.dependencies().unwrap();
    let volume = transport
        .inspect_dependency_volume(binding, Instant::now() + Duration::from_secs(10))
        .await
        .unwrap();
    binding.verify_volume_document(volume.stdout()).unwrap();
    dispose_verified_prepared_volume(
        transport,
        source.plan(),
        Instant::now() + Duration::from_secs(30),
    )
    .await
    .unwrap();
}

const FIXTURE_SCRIPT: &str = r#"import os
from qd_demo_data import result
assert result() == 2.5
assert os.statvfs('/environment').f_flag & os.ST_RDONLY
try:
    with open('/environment/site-packages/qd_demo_math/__init__.py', 'w') as stream:
        stream.write('corrupted')
except OSError:
    pass
else:
    raise AssertionError('environment writable')
print('dependency-result: 2.5')
"#;

#[tokio::test]
#[ignore = "requires approved fixture wheels prepared by the trusted dependency administrator"]
async fn executes_shared_fixture_environment() {
    let (mut environment, directory, transport) = setup().await;
    bind_environment(&mut environment, false);
    run_dependency_script(
        &transport,
        &environment,
        "d-fixture",
        FIXTURE_SCRIPT,
        "dependency-result: 2.5\n",
    )
    .await;
    let a = format!("{FIXTURE_SCRIPT}\nprint('sandbox-A')\n");
    let b = format!("{FIXTURE_SCRIPT}\nprint('sandbox-B')\n");
    tokio::join!(
        run_dependency_script(
            &transport,
            &environment,
            "d-concurrent-a",
            &a,
            "dependency-result: 2.5\nsandbox-A\n"
        ),
        run_dependency_script(
            &transport,
            &environment,
            "d-concurrent-b",
            &b,
            "dependency-result: 2.5\nsandbox-B\n"
        )
    );
    fs::remove_dir(directory).unwrap();
    println!("M05_D7_FIXTURE_EXECUTION_OK");
}

#[tokio::test]
#[ignore = "requires trusted fixture volume and a deliberately mismatched expected manifest"]
async fn denies_mismatched_dependency_manifest_before_release() {
    let (mut environment, directory, transport) = setup().await;
    bind_environment(&mut environment, true);
    let fixture = Fixture::new(
        &environment,
        "d-wrong-manifest",
        "raise AssertionError('must never launch')\n",
    );
    let source = fixture.prepare(&transport, &environment).await;
    let mut supervisor = fixture.supervisor(&environment, &source);
    let cancel = AtomicBool::new(false);
    let deadline = Instant::now() + Duration::from_secs(45);
    let result = supervisor
        .run(
            &transport,
            0,
            &cancel,
            deadline,
            deadline + Duration::from_secs(60),
        )
        .await;
    let evidence = supervisor.execution_result();
    assert!(!evidence.gate_release_requested && !evidence.gate_release_acknowledged);
    assert_ne!(evidence.outcome, LocalOutcome::Succeeded);
    assert!(result.is_err() || evidence.process_exit_code == Some(125));
    // Preserve uncertainty and use a separately authorized exact-attempt recovery.
    let deadline = Instant::now() + RECOVERY_BUDGET;
    let report = reconcile_attempt(
        &transport,
        fixture.recovery(&environment),
        fixture.grant(&environment, deadline, true),
        deadline,
    )
    .await
    .unwrap();
    assert_eq!(report.after.state.execution, ProcessState::Absent);
    assert_eq!(report.after.state.parent, ParentState::Absent);
    assert!(!report.after.state.source_present);
    let binding = environment.approved.dependencies().unwrap();
    let volume = transport
        .inspect_dependency_volume(binding, Instant::now() + Duration::from_secs(10))
        .await
        .unwrap();
    binding.verify_volume_document(volume.stdout()).unwrap();
    fs::remove_dir(directory).unwrap();
    println!("M05_D7_MANIFEST_REJECTION_OK");
}

#[tokio::test]
#[ignore = "requires administrator-approved real NumPy, Pandas and SciPy wheels"]
async fn executes_real_numerical_environment() {
    let (mut environment, directory, transport) = setup().await;
    bind_environment(&mut environment, false);
    let script = r#"import numpy as np
import pandas as pd
from scipy.optimize import minimize
returns = pd.DataFrame({'a': [0.01, 0.02, -0.01, 0.03], 'b': [0.02, -0.01, 0.01, 0.02]})
cov = returns.cov().to_numpy()
result = minimize(lambda w: w @ cov @ w, np.array([0.5,0.5]), bounds=[(0,1),(0,1)], constraints={'type':'eq','fun':lambda w:w.sum()-1})
assert result.success
assert abs(result.x.sum() - 1) < 1e-8
assert np.isfinite(result.fun)
print('numerical-environment: OK')
"#;
    run_dependency_script(
        &transport,
        &environment,
        "d-numerical",
        script,
        "numerical-environment: OK\n",
    )
    .await;
    fs::remove_dir(directory).unwrap();
    println!("M05_D7_REAL_NUMERICAL_OK");
}

// W acceptance uses the actual worker's runtime adapter and lease monitor.
// The controlled coordinator is deliberately in-process; not a real backend.
mod worker_acceptance {
    use super::*;
    use crate::worker::{
        bridge::Coordinator,
        capacity::Budget,
        contracts::{Job, Key},
        native::{EnvironmentConfig, NativeRuntime},
        service::{Settings, run_attempt},
    };
    use serde_json::Value;
    use std::{cell::Cell, future::Future, pin::Pin};

    struct CoordinatorFixture {
        renewals: Cell<u32>,
        revoke_after: Option<u32>,
    }
    impl Coordinator for CoordinatorFixture {
        fn call(
            &self,
            request: Value,
        ) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
            Box::pin(async move {
                assert_eq!(request["operation"], "renew");
                let next = self.renewals.get() + 1;
                self.renewals.set(next);
                if self.revoke_after.is_some_and(|n| next >= n) {
                    return Err("injected coordination loss".into());
                }
                Ok(
                    json!({"key":request["payload"],"requestId":request["requestId"],"remainingMs":if next==1 {2000} else {120000},"ownershipRemainingMs":120000,"directive":"RUN_ALLOWED"}),
                )
            })
        }
    }
    fn settings() -> Settings {
        Settings {
            worker_id: "worker-linux-acceptance".into(),
            budget: Budget {
                slots: 2,
                per_researcher: 1,
                cpu_millicores: 2 * STANDARD_SCRIPT_LIMITS.cpu_millicores,
                memory_bytes: 2 * STANDARD_SCRIPT_LIMITS.memory_bytes,
                writable_bytes: 2 * STANDARD_SCRIPT_LIMITS.writable_bytes,
                processes: 64,
                output_bytes: 2 * STANDARD_SCRIPT_LIMITS.max_output_bytes,
            },
            heartbeat_ms: 250,
            margin_ms: 500,
            poll_ms: 100,
            drain_ms: 120000,
            observed_run_acceptance: false,
            environment_coordination_digest: None,
        }
    }
    fn job(f: &Fixture, environment: &AcceptanceEnvironment, user: &str) -> Job {
        let a = f.specification.attempt();
        let mut hex = String::with_capacity(f.archive.len() * 2);
        use std::fmt::Write as _;
        for byte in &f.archive {
            write!(&mut hex, "{byte:02x}").unwrap();
        }
        Job {
            key: Key {
                execution_id: a.execution_id().into(),
                attempt_id: a.attempt_id().into(),
                worker_id: a.worker_id().into(),
                fence_generation: a.fence_generation(),
            },
            researcher_id: user.into(),
            revision_id: "revision-1".into(),
            source_digest: f.specification.source_digest().into(),
            environment_digest: environment.approved.identity().digest.clone(),
            entry_id: "main".into(),
            entry_path: "main.py".into(),
            mode: "SCRIPT".into(),
            policy_version: POLICY_VERSION.into(),
            resource_profile_id: RESOURCE_PROFILE_ID.into(),
            metadata: String::from_utf8(f.metadata.clone()).unwrap(),
            working_directory: None,
            market_datasets: None,
            archive_hex: hex,
        }
    }
    fn runtime(environment: &AcceptanceEnvironment, transport: DockerTransport) -> NativeRuntime {
        NativeRuntime::new(
            transport,
            environment.engine_id.clone(),
            environment.provisioner_image_id.clone(),
            0,
            vec![EnvironmentConfig {
                digest: environment.approved.identity().digest.clone(),
                image_id: environment.approved.image_id().into(),
                python_version: environment.approved.identity().python_version.clone(),
                base_reference: environment.base_reference.clone(),
                lock_path: Some(PathBuf::from("/qd-d-lock.json")),
                receipt_path: Some(PathBuf::from("/qd-d-receipt.json")),
            }],
        )
        .unwrap()
    }
    #[tokio::test]
    #[ignore = "requires trusted native worker acceptance host and prepared fixture environment"]
    async fn runs_native_worker_attempts_and_recovery() {
        let (mut environment, directory, transport) = setup().await;
        bind_environment(&mut environment, false);
        let abandoned = Fixture::new(&environment, "w-abandoned", "print('not executed')\n");
        let source = abandoned.prepare(&transport, &environment).await;
        assert_eq!(source.phase(), SourcePreparationPhase::Prepared);
        let a = job(
            &Fixture::new(&environment, "w-a", FIXTURE_SCRIPT),
            &environment,
            "researcher-a",
        );
        let b = job(
            &Fixture::new(&environment, "w-b", FIXTURE_SCRIPT),
            &environment,
            "researcher-b",
        );
        let recovery = job(&abandoned, &environment, "researcher-c");
        let runtime = runtime(&environment, transport);
        runtime.ready().await.unwrap();
        let recovered = runtime
            .recover(
                &recovery.record(),
                &recovery,
                Instant::now() + RECOVERY_BUDGET,
            )
            .await
            .unwrap();
        assert!(recovered.sandbox_removed && recovered.source_disposed);
        assert_eq!(recovered.capture_status, "Unavailable");
        struct StopCoordinator {
            ack: Cell<bool>,
        }
        impl Coordinator for StopCoordinator {
            fn call(
                &self,
                request: Value,
            ) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
                Box::pin(async move {
                    match request["operation"].as_str().unwrap() {
                        "renew" => Ok(
                            json!({"key":request["payload"],"requestId":request["requestId"],"remainingMs":120000,"ownershipRemainingMs":120000,"directive":"STOP_ONLY","stopDirective":{"reason":"POLICY_REVOKED","requestedAt":"2026-12-09T00:00:00Z","stateRevision":5}}),
                        ),
                        "stopAck" => {
                            assert_eq!(request["payload"]["directiveStateRevision"], 5);
                            self.ack.set(true);
                            Ok(
                                json!({"key":request["payload"]["key"],"requestId":request["requestId"],"directiveStateRevision":5,"accepted":true}),
                            )
                        }
                        _ => Err("unexpected stop fixture operation".into()),
                    }
                })
            }
        }
        let stopped = job(
            &Fixture::new(
                &environment,
                "w-stop-before-preparation",
                "raise RuntimeError('must never run')\n",
            ),
            &environment,
            "researcher-stop",
        );
        let stop_coordinator = StopCoordinator {
            ack: Cell::new(false),
        };
        let stopped_result = run_attempt(
            &runtime,
            &stop_coordinator,
            &settings(),
            &stopped,
            "worker-stop",
            &AtomicBool::new(false),
        )
        .await;
        assert!(stop_coordinator.ack.get());
        assert_eq!(stopped_result.never_allocated, Some(true));
        assert!(!stopped_result.gate_released && !stopped_result.requires_reconciliation);
        assert_eq!(stopped_result.stop_directive.unwrap().state_revision, 5);
        println!("M05_W_STOP_DIRECTIVE_ACK_OK");
        let c = CoordinatorFixture {
            renewals: Cell::new(0),
            revoke_after: None,
        };
        let d = CoordinatorFixture {
            renewals: Cell::new(0),
            revoke_after: None,
        };
        let settings = settings();
        let shutdown = AtomicBool::new(false);
        let (left, right) = tokio::join!(
            run_attempt(&runtime, &c, &settings, &a, "worker-a", &shutdown),
            run_attempt(&runtime, &d, &settings, &b, "worker-b", &shutdown)
        );
        for evidence in [left, right] {
            assert_eq!(evidence.outcome, "Succeeded");
            assert_eq!(evidence.stdout, "dependency-result: 2.5\n");
            assert!(
                evidence.sandbox_removed
                    && evidence.source_disposed
                    && !evidence.requires_reconciliation
            );
        }
        assert!(c.renewals.get() > 1 && d.renewals.get() > 1);
        let loss = CoordinatorFixture {
            renewals: Cell::new(0),
            revoke_after: Some(2),
        };
        let interrupted = job(
            &Fixture::new(
                &environment,
                "w-lease-loss",
                "import time\ntime.sleep(30)\n",
            ),
            &environment,
            "researcher-d",
        );
        let evidence = run_attempt(
            &runtime,
            &loss,
            &settings,
            &interrupted,
            "worker-loss",
            &shutdown,
        )
        .await;
        assert_ne!(evidence.outcome, "Succeeded");
        assert!(matches!(
            evidence.control_signal.as_deref(),
            Some(
                "ExecutionRenewalUnavailable"
                    | "ExecutionAuthorityExpired"
                    | "OwnershipAuthorityLost"
                    | "CoordinationAuthorityUnverified"
            )
        ));
        // Transport loss does not itself erase a still-valid ownership grant.
        // Either verified closure/no allocation or explicit recovery is required.
        if evidence.requires_reconciliation {
            let recovered = runtime
                .recover(
                    &interrupted.record(),
                    &interrupted,
                    Instant::now() + RECOVERY_BUDGET,
                )
                .await
                .unwrap();
            assert!(recovered.sandbox_removed && recovered.source_disposed);
        } else {
            assert!(
                evidence.never_allocated == Some(true)
                    || (evidence.sandbox_removed && evidence.source_disposed)
            );
            assert!(evidence.cleanup_observation.is_some());
        }
        fs::remove_dir(directory).unwrap();
        println!("M05_W_NATIVE_ADAPTER_OK");
    }
    #[tokio::test]
    #[ignore = "requires administrator-approved numerical environment"]
    async fn runs_native_worker_numerical_attempt() {
        let (mut environment, directory, transport) = setup().await;
        bind_environment(&mut environment, false);
        let assignment = job(
            &Fixture::new(
                &environment,
                "w-numerical",
                "import numpy as np\nimport pandas as pd\nfrom scipy.optimize import minimize\nx=pd.DataFrame({'a':[1.,2.,3.],'b':[3.,2.,1.]})\nassert np.isfinite(x.cov().to_numpy()).all()\nassert minimize(lambda w: (w[0]-1)**2,[0.]).success\nprint('worker numerical: OK')\n",
            ),
            &environment,
            "researcher-a",
        );
        let runtime = runtime(&environment, transport);
        runtime.ready().await.unwrap();
        let c = CoordinatorFixture {
            renewals: Cell::new(0),
            revoke_after: None,
        };
        let evidence = run_attempt(
            &runtime,
            &c,
            &settings(),
            &assignment,
            "worker-numerical",
            &AtomicBool::new(false),
        )
        .await;
        assert_eq!(evidence.outcome, "Succeeded");
        assert_eq!(evidence.stdout, "worker numerical: OK\n");
        assert!(
            evidence.sandbox_removed
                && evidence.source_disposed
                && !evidence.requires_reconciliation
        );
        fs::remove_dir(directory).unwrap();
        println!("M05_W_NATIVE_NUMERICAL_OK");
    }
    /// Receipt availability is separate from registration. This test uses the
    /// actual already-prepared D volume; no administrative cache mutation.
    #[tokio::test]
    #[ignore = "requires trusted host and prepared fixture environment"]
    async fn runs_lazy_environment_receipt_acceptance() {
        let (mut environment, directory, transport) = setup().await;
        bind_environment(&mut environment, false);
        let receipt_directory = directory.with_extension("lazy-receipt");
        fs::DirBuilder::new()
            .mode(0o700)
            .create(&receipt_directory)
            .unwrap();

        let receipt = receipt_directory.join("lazy-receipt.json");
        let digest = environment.approved.identity().digest.clone();
        let config = EnvironmentConfig {
            digest: digest.clone(),
            image_id: environment.approved.image_id().into(),
            python_version: environment.approved.identity().python_version.clone(),
            base_reference: environment.base_reference.clone(),
            lock_path: Some(PathBuf::from("/qd-d-lock.json")),
            receipt_path: Some(receipt.clone()),
        };
        let assignment = job(
            &Fixture::new(&environment, "w8-lazy", FIXTURE_SCRIPT),
            &environment,
            "researcher-lazy",
        );
        let runtime = NativeRuntime::new_with_lazy(
            transport,
            environment.engine_id.clone(),
            environment.provisioner_image_id.clone(),
            0,
            vec![config],
            true,
        )
        .unwrap();
        runtime.ready().await.unwrap();
        assert!(runtime.registered(&digest));
        assert!(!runtime.has_environment(&digest));
        runtime.verify_idle_inventory().await.unwrap();
        let missing = runtime
            .environment_inventory("worker-linux-acceptance", &digest, true)
            .await
            .unwrap();
        assert_eq!(missing.state, "MISSING");
        assert!(missing.can_prepare);
        assert_eq!(missing.runtime_image_id, environment.approved.image_id());
        assert!(
            runtime
                .environment_inventory("worker-linux-acceptance", "sha256:invalid", true)
                .await
                .is_err()
        );
        let guard =
            crate::worker::lease_guard::LeaseGuard::new(Instant::now() + Duration::from_secs(60))
                .unwrap();
        let evidence = runtime
            .execute(
                &assignment,
                &guard,
                Instant::now() + Duration::from_secs(60),
            )
            .await;
        assert_eq!(evidence.outcome, "EnvironmentNotReady");
        assert_eq!(evidence.never_allocated, Some(true));
        // Invalid existing receipt is not a cold cache or preparation request.
        fs::write(&receipt, b"invalid receipt").unwrap();
        assert!(
            runtime
                .environment_inventory("worker-linux-acceptance", &digest, true)
                .await
                .is_err()
        );
        fs::copy("/qd-d-receipt.json", &receipt).unwrap();
        runtime.verify_environment(&digest).await.unwrap();
        let ready = runtime
            .environment_inventory("worker-linux-acceptance", &digest, true)
            .await
            .unwrap();
        assert_eq!(ready.state, "READY");
        assert!(!ready.can_prepare);
        let coordinator = CoordinatorFixture {
            renewals: Cell::new(0),
            revoke_after: None,
        };
        let evidence = run_attempt(
            &runtime,
            &coordinator,
            &settings(),
            &assignment,
            "w8-lazy",
            &AtomicBool::new(false),
        )
        .await;
        assert_eq!(evidence.outcome, "Succeeded");
        assert_eq!(evidence.stdout, "dependency-result: 2.5\n");
        assert!(
            evidence.source_disposed
                && evidence.sandbox_removed
                && !evidence.requires_reconciliation
        );
        fs::remove_file(receipt).unwrap();
        assert!(!runtime.has_environment(&digest));
        fs::remove_dir(receipt_directory).unwrap();
        fs::remove_dir(directory).unwrap();
        println!("M05_P9B_ENVIRONMENT_INVENTORY_OK");
        println!("M05_W8_LAZY_RECEIPT_OK");
    }
    /// Measure real native adapter throughput for fixed warm fixture workloads.
    /// No speed target: Docker Desktop and dedicated Linux differ substantially.
    #[tokio::test]
    #[ignore = "requires trusted host and prepared fixture environment"]
    async fn benchmarks_worker_native_fixture() {
        let (mut environment, directory, transport) = setup().await;
        bind_environment(&mut environment, false);
        let runtime = runtime(&environment, transport);
        runtime.ready().await.unwrap();
        let settings = settings();
        let shutdown = AtomicBool::new(false);
        let check = |e: crate::worker::contracts::Evidence| {
            assert_eq!(e.outcome, "Succeeded");
            assert_eq!(e.stdout, "dependency-result: 2.5\n");
            assert!(e.sandbox_removed && e.source_disposed && !e.requires_reconciliation);
        };
        let jobs = (0..4)
            .map(|i| {
                job(
                    &Fixture::new(&environment, &format!("w8-benchmark-{i}"), FIXTURE_SCRIPT),
                    &environment,
                    &format!("researcher-{i}"),
                )
            })
            .collect::<Vec<_>>();
        let sequential = Instant::now();
        for (i, assignment) in jobs[..2].iter().enumerate() {
            let c = CoordinatorFixture {
                renewals: Cell::new(0),
                revoke_after: None,
            };
            check(
                run_attempt(
                    &runtime,
                    &c,
                    &settings,
                    assignment,
                    &format!("bench-seq-{i}"),
                    &shutdown,
                )
                .await,
            );
        }
        let sequential_ms = sequential.elapsed().as_millis();
        let c = CoordinatorFixture {
            renewals: Cell::new(0),
            revoke_after: None,
        };
        let d = CoordinatorFixture {
            renewals: Cell::new(0),
            revoke_after: None,
        };
        let concurrent = Instant::now();
        let (a, b) = tokio::join!(
            run_attempt(&runtime, &c, &settings, &jobs[2], "bench-con-a", &shutdown),
            run_attempt(&runtime, &d, &settings, &jobs[3], "bench-con-b", &shutdown)
        );
        check(a);
        check(b);
        let concurrent_ms = concurrent.elapsed().as_millis();
        println!(
            "M05_W8_BENCHMARK_METRICS sequential_jobs=2 sequential_ms={sequential_ms} concurrent_jobs=2 concurrent_ms={concurrent_ms}"
        );
        fs::remove_dir(directory).unwrap();
        println!("M05_W8_NATIVE_BENCHMARK_OK");
    }
    // Requires a dedicated clean host; intentionally refuses unknown old test resources.
    #[tokio::test]
    #[ignore = "requires clean dedicated host, no abandoned QuantDesk attempt resources"]
    async fn runs_permanent_service_on_clean_host() {
        use crate::worker::{
            contracts::Evidence,
            journal::{Delivery, Journal},
            service::Worker,
        };
        use std::{cell::RefCell, collections::VecDeque, rc::Rc};
        struct ServiceCoordinator {
            jobs: RefCell<VecDeque<Job>>,
            results: RefCell<Vec<Value>>,
            reports: RefCell<Vec<Value>>,
            shutdown: Rc<AtomicBool>,
        }
        impl Coordinator for ServiceCoordinator {
            fn call(
                &self,
                request: Value,
            ) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
                Box::pin(async move {
                    let id = &request["requestId"];
                    let payload = &request["payload"];
                    match request["operation"].as_str().unwrap() {
                        "health" => {
                            Ok(json!({"requestId":id,"workerId":payload["workerId"],"ready":true}))
                        }
                        "claim" => {
                            Ok(json!({"requestId":id,"job":self.jobs.borrow_mut().pop_front()}))
                        }
                        "renew" => Ok(
                            json!({"requestId":id,"key":payload,"remainingMs":120000,"ownershipRemainingMs":120000,"directive":"RUN_ALLOWED"}),
                        ),
                        "progress" => {
                            Ok(json!({"requestId":id,"key":payload["key"],"accepted":true}))
                        }
                        "outputReport" => {
                            let mut reports = self.reports.borrow_mut();
                            if !reports.iter().any(|r| r == payload) {
                                reports.push(payload.clone());
                                return Err("injected lost report acknowledgement".into());
                            }
                            Ok(
                                json!({"requestId":id,"key":payload["key"],"reportId":payload["report"]["reportId"],"reportSequence":payload["report"]["reportSequence"],"accepted":true}),
                            )
                        }
                        "result" => {
                            let mut results = self.results.borrow_mut();
                            results.push(payload.clone());
                            if results.len() == 3 {
                                self.shutdown.store(true, Ordering::Release);
                            }
                            Ok(
                                json!({"requestId":id,"key":payload["record"]["key"],"accepted":true}),
                            )
                        }
                        other => Err(format!("unexpected operation {other}")),
                    }
                })
            }
        }
        let (mut environment, directory, transport) = setup().await;
        bind_environment(&mut environment, false);
        let a = job(
            &Fixture::new(&environment, "w-service-a", FIXTURE_SCRIPT),
            &environment,
            "researcher-a",
        );
        let b = job(
            &Fixture::new(&environment, "w-service-b", FIXTURE_SCRIPT),
            &environment,
            "researcher-b",
        );
        let runtime = runtime(&environment, transport);
        let journal_path = directory.with_extension("worker-journal");
        fs::DirBuilder::new()
            .mode(0o700)
            .create(&journal_path)
            .unwrap();
        let journal = Journal::open(&journal_path, 0).unwrap();
        let staged = job(
            &Fixture::new(
                &environment,
                "w-outbox-restart",
                "raise RuntimeError('must not run')\n",
            ),
            &environment,
            "researcher-c",
        );
        journal.begin(&staged.record()).unwrap();
        journal
            .stage_delivery(&Delivery {
                request_id: "stable-restart-result".into(),
                operation: "result".into(),
                evidence: Evidence::unlaunched(staged.record(), "StoppedBeforePreparation", false),
            })
            .unwrap();
        drop(journal);
        let journal = Journal::open(&journal_path, 0).unwrap();
        let shutdown = Rc::new(AtomicBool::new(false));
        let coordinator = Rc::new(ServiceCoordinator {
            jobs: RefCell::new(VecDeque::from([a, b])),
            results: RefCell::new(Vec::new()),
            reports: RefCell::new(Vec::new()),
            shutdown: shutdown.clone(),
        });
        let service = Worker::new(settings(), runtime, coordinator.clone(), journal).unwrap();
        let local = tokio::task::LocalSet::new();
        let service_started = Instant::now();
        tokio::time::timeout(
            Duration::from_secs(240),
            local.run_until(service.run(shutdown)),
        )
        .await
        .unwrap()
        .unwrap();
        println!(
            "M05_W8_SERVICE_METRICS jobs=2 replayed_results=1 elapsed_ms={}",
            service_started.elapsed().as_millis()
        );
        let results = coordinator.results.borrow();
        assert_eq!(results.len(), 3);
        assert_eq!(results[0]["neverAllocated"], true);
        assert_eq!(results[0]["outcome"], "StoppedBeforePreparation");
        assert_eq!(coordinator.reports.borrow().len(), 2);
        for result in results.iter().skip(1) {
            assert_eq!(result["outcome"], "Succeeded");
            assert_eq!(result["sourceDisposed"], true);
            assert_eq!(result["stdout"], "dependency-result: 2.5\n");
        }
        drop(results);
        drop(service);
        fs::remove_dir_all(journal_path).unwrap();
        fs::remove_dir(directory).unwrap();
        println!("M05_W_PERMANENT_SERVICE_OK");
    }
    #[tokio::test]
    #[ignore = "requires clean dedicated host and release worker/fixture executables"]
    async fn restarts_actual_worker_after_live_process_loss() {
        use crate::worker::journal::Journal;
        let (mut environment, directory, transport) = setup().await;
        bind_environment(&mut environment, false);
        transport
            .verify_worker_idle_inventory(Instant::now() + Duration::from_secs(20))
            .await
            .unwrap();
        let fixture = Fixture::new(&environment, "w-daemon-crash", RESISTANT_SCRIPT);
        let assignment = job(&fixture, &environment, "researcher-daemon");
        let root = PathBuf::from(format!("/tmp/quantdesk-w-daemon-{}", environment.run_id));
        fs::DirBuilder::new().mode(0o700).create(&root).unwrap();
        let journal_path = root.join("journal");
        fs::DirBuilder::new()
            .mode(0o700)
            .create(&journal_path)
            .unwrap();
        let state_path = root.join("state.json");
        fs::write(
            &state_path,
            serde_json::to_vec(
                &json!({"job":assignment,"claimId":null,"allowRecovery":false,"recovered":null}),
            )
            .unwrap(),
        )
        .unwrap();
        let release = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join("target/release");
        let worker_binary = release.join("quantdesk-strategy-runner");
        let bridge_binary = release.join("worker-coordinator-fixture");
        assert!(
            worker_binary.is_file() && bridge_binary.is_file(),
            "release binaries must be built before acceptance"
        );
        let config = root.join("worker.json");
        fs::write(&config,serde_json::to_vec(&json!({
            "settings":{"workerId":"worker-linux-acceptance","budget":settings().budget,"heartbeatMs":250,"marginMs":500,"pollMs":100,"drainMs":120000},
            "engineId":environment.engine_id,"provisionerImageId":environment.provisioner_image_id,"ownerUid":0,
            "dockerExecutable":"/usr/local/bin/docker","dockerConfigDirectory":directory,"journalDirectory":journal_path,
            "environments":[{"digest":environment.approved.identity().digest,"imageId":environment.approved.image_id(),"pythonVersion":environment.approved.identity().python_version,"baseReference":environment.base_reference,"lockPath":"/qd-d-lock.json","receiptPath":"/qd-d-receipt.json"}],
            "bridgeExecutable":bridge_binary,"bridgeArguments":["--acceptance-only",root],"bridgeTimeoutMs":5000
        })).unwrap()).unwrap();
        let spawn = || {
            let mut command = tokio::process::Command::new(&worker_binary);
            command.arg("--config").arg(&config).kill_on_drop(true);
            command.spawn().unwrap()
        };
        let mut worker = spawn();
        let plan =
            AttemptCgroupPlan::new(&fixture.plan(&environment), CgroupDriver::CgroupFs).unwrap();
        let deadline = Instant::now() + Duration::from_secs(45);
        loop {
            assert!(
                Instant::now() < deadline,
                "daemon did not reach live researcher workload; preserve fixture"
            );
            assert!(
                worker.try_wait().unwrap().is_none(),
                "worker exited before crash injection"
            );
            if let Ok(inventory) = discover_attempt(
                &transport,
                fixture.recovery(&environment),
                Instant::now() + Duration::from_secs(5),
            )
            .await
                && inventory.state.execution == ProcessState::Running
                && let Some(execution) = inventory.execution
                && count_researcher_children(&plan.expected_container_path(&execution.id).unwrap())
                    == 2
            {
                break;
            }
            tokio::time::sleep(Duration::from_millis(200)).await;
        }
        // Crash only after independent observation of actual researcher children.
        assert!(
            Journal::open(&journal_path, 0).is_err(),
            "duplicate host lock unexpectedly available"
        );
        worker.kill().await.unwrap();
        assert!(!worker.wait().await.unwrap().success());
        let before = discover_attempt(
            &transport,
            fixture.recovery(&environment),
            Instant::now() + Duration::from_secs(10),
        )
        .await
        .unwrap();
        assert_eq!(before.state.execution, ProcessState::Running);
        // The controlled coordinator grants recovery only after the original
        // daemon is confirmed dead. No replacement launch is granted.
        // Acquire the fixture coordinator lock before updating its state.
        let lock = fs::OpenOptions::new()
            .read(true)
            .write(true)
            .open(root.join("lock"))
            .unwrap();
        lock.lock().unwrap();
        let mut state: Value = serde_json::from_slice(&fs::read(&state_path).unwrap()).unwrap();
        state["allowRecovery"] = json!(true);
        fs::write(&state_path, serde_json::to_vec(&state).unwrap()).unwrap();
        drop(lock);
        let mut replacement = spawn();
        let deadline = Instant::now() + Duration::from_secs(100);
        loop {
            assert!(
                Instant::now() < deadline,
                "daemon recovery not acknowledged; preserve fixture"
            );
            assert!(
                replacement.try_wait().unwrap().is_none(),
                "replacement daemon exited during recovery"
            );
            let state: Value = serde_json::from_slice(&fs::read(&state_path).unwrap()).unwrap();
            if state["recovered"]["sandboxRemoved"] == true
                && state["recovered"]["sourceDisposed"] == true
            {
                assert_eq!(state["recovered"]["captureStatus"], "Unavailable");
                break;
            }
            tokio::time::sleep(Duration::from_millis(200)).await;
        }
        transport
            .verify_worker_idle_inventory(Instant::now() + Duration::from_secs(20))
            .await
            .unwrap();
        // Allow recovery acknowledgement and marker completion before drain.
        tokio::time::sleep(Duration::from_secs(1)).await;
        let pid = replacement.id().unwrap().to_string();
        assert!(
            std::process::Command::new("/bin/kill")
                .args(["-TERM", &pid])
                .status()
                .unwrap()
                .success()
        );
        assert!(
            tokio::time::timeout(Duration::from_secs(30), replacement.wait())
                .await
                .unwrap()
                .unwrap()
                .success()
        );
        let journal = Journal::open(&journal_path, 0).unwrap();
        assert!(journal.pending().unwrap().is_empty());
        assert!(journal.pending_claim().unwrap().is_none());
        drop(journal);
        fs::remove_dir_all(root).unwrap();
        fs::remove_dir(directory).unwrap();
        println!("M05_W_ACTUAL_DAEMON_RESTART_OK");
    }
}

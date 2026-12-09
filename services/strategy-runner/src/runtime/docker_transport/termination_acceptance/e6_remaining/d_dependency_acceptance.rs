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

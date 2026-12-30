use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, validate_source_archive,
};
use quantdesk_strategy_runner::runtime::validated_workspace::validate_workspace_paths;
use quantdesk_strategy_runner::runtime::workspace_manifest::validate_workspace_hierarchy;
use quantdesk_strategy_runner::worker::contracts::{
    Directive, EnvironmentInventory, EnvironmentSyncReply, Job, Lease,
};
use serde_json::Value;
use std::time::{Duration, Instant};

const FIXTURE: &str =
    include_str!("../../../contracts/fixtures/worker-private/v1/assignment-acceptance.json");

#[test]
fn decodes_assignment_archive_and_stop_only_lease() {
    let fixture: Value = serde_json::from_str(FIXTURE).unwrap();

    let job: Job = serde_json::from_value(fixture["claim"]["job"].clone()).unwrap();

    job.validate("assignment-fixture").unwrap();

    let bytes = job.archive().unwrap();

    let metadata = ArchiveMetadata::from_json(job.metadata.as_bytes()).unwrap();

    let archive = validate_source_archive(&bytes, &metadata).unwrap();

    let hierarchy = validate_workspace_hierarchy(&archive).unwrap();

    let workspace = validate_workspace_paths(&hierarchy).unwrap();

    assert_eq!(archive.digest(), job.source_digest);

    assert_eq!(
        workspace
            .verify_python_entry_point(&job.entry_id, &job.entry_path)
            .unwrap(),
        job.entry_path
    );

    let lease: Lease = serde_json::from_value(fixture["lease"].clone()).unwrap();

    assert_eq!(lease.directive, Directive::StopOnly);

    assert_eq!(
        lease.stop_directive.as_ref().unwrap().reason,
        "POLICY_REVOKED"
    );

    // STOP_ONLY must never authorize Python computation.
    let now = Instant::now();

    assert!(
        lease
            .deadline(&job.key, &lease.request_id, now, Duration::from_secs(2),)
            .is_err(),
        "STOP_ONLY must not provide a computation deadline"
    );

    // STOP_ONLY must preserve explicit resource ownership
    // so the worker can perform controlled cleanup.
    assert_eq!(lease.ownership_remaining_ms, Some(15000));

    assert!(
        lease
            .ownership_deadline(&job.key, &lease.request_id, now, Duration::from_secs(2),)
            .is_ok(),
        "STOP_ONLY must preserve its independent ownership deadline"
    );

    assert!(job.validate("different-worker").is_err());
}

#[test]
fn environment_preflight_binds_preparation_to_registered_digest() {
    let fixture: Value = serde_json::from_str(FIXTURE).unwrap();

    let request = &fixture["environmentSync"];

    let id = request["requestId"].as_str().unwrap();

    let inventory: EnvironmentInventory =
        serde_json::from_value(request["payload"].clone()).unwrap();

    let reply: EnvironmentSyncReply =
        serde_json::from_value(fixture["environmentSyncReply"].clone()).unwrap();

    assert_eq!(
        serde_json::to_value(&inventory).unwrap(),
        request["payload"]
    );

    assert!(reply.validate(id, &inventory).is_ok());

    assert!(reply.validate("wrong-request", &inventory).is_err());

    let mut wrong = reply.clone();
    wrong.prepare_digest = Some(inventory.runtime_image_id.clone());

    assert!(wrong.validate(id, &inventory).is_err());

    let mut wrong = reply.clone();
    wrong.claim_allowed = true;

    assert!(wrong.validate(id, &inventory).is_err());

    let mut ready = inventory.clone();
    ready.state = "READY".into();
    ready.can_prepare = false;

    assert!(reply.validate(id, &ready).is_err());

    let mut allowed = reply;
    allowed.claim_allowed = true;
    allowed.prepare_digest = None;

    assert!(allowed.validate(id, &ready).is_ok());

    assert!(allowed.validate(id, &inventory).is_err());
}

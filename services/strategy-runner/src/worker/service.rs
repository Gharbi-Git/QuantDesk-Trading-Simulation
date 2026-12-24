// FILE: services/strategy-runner/src/worker/service.rs

//! Long-running worker coordination. All mutations are owned by existing native
//! runtime primitives. The private coordinator adapter is not a QEC publisher.
use super::{
    bridge::Coordinator,
    capacity::{Budget, Reservations},
    contracts::{
        Directive, EnvironmentSyncReply, Evidence, Job, Key, Lease, StopDirective, digest,
    },
    journal::{Delivery, Journal},
    lease_guard::LeaseGuard,
    native::NativeRuntime,
};
use serde::Deserialize;
use serde_json::{Value, json};
use std::{
    rc::Rc,
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering},
    },
    time::{Duration, Instant, SystemTime, UNIX_EPOCH},
};
use tokio::{sync::oneshot, task::JoinSet};

#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Settings {
    pub worker_id: String,
    pub budget: Budget,
    pub heartbeat_ms: u64,
    pub margin_ms: u64,
    pub poll_ms: u64,
    pub drain_ms: u64,
    #[serde(default)]
    pub observed_run_acceptance: bool,
    #[serde(default)]
    pub environment_coordination_digest: Option<String>,
}
impl Settings {
    pub fn validate(&self) -> Result<(), String> {
        crate::runtime::workspace_manifest::validate_identifier(&self.worker_id)
            .map_err(|_| "worker ID")?;
        if self
            .environment_coordination_digest
            .as_ref()
            .is_some_and(|d| !self.observed_run_acceptance || !digest(d))
        {
            return Err(
                "environment coordination requires observed-run acceptance and a registered digest"
                    .into(),
            );
        }
        if !self.budget.valid()
            || !(100..=10_000).contains(&self.heartbeat_ms)
            || !(250..=10_000).contains(&self.margin_ms)
            || !(100..=10_000).contains(&self.poll_ms)
            || !(30_000..=300_000).contains(&self.drain_ms)
        {
            return Err("invalid worker timing or budget".into());
        }
        Ok(())
    }
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Claim {
    request_id: String,
    job: Option<Job>,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Health {
    request_id: String,
    worker_id: String,
    ready: bool,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Ack {
    request_id: String,
    key: Key,
    accepted: bool,
}
#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct Recovery {
    request_id: String,
    job: Job,
    remaining_ms: u64,
    exclusive_abandonment: bool,
}
fn decode<T: serde::de::DeserializeOwned>(v: Value) -> Result<T, String> {
    serde_json::from_value(v).map_err(|_| "invalid coordinator reply".into())
}
fn message(operation: &str, id: &str, payload: Value) -> Value {
    json!({"protocol":"qd-local-worker-v1","operation":operation,"requestId":id,"payload":payload})
}
fn session() -> Result<String, String> {
    Ok(format!(
        "{}-{}",
        std::process::id(),
        SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map_err(|_| "clock invalid")?
            .as_nanos()
    ))
}
async fn ack(
    coordinator: &dyn Coordinator,
    operation: &str,
    id: &str,
    key: &Key,
    payload: Value,
) -> Result<(), String> {
    let response: Ack = decode(coordinator.call(message(operation, id, payload)).await?)?;
    if response.request_id != id || response.key != *key || !response.accepted {
        return Err("coordinator did not acknowledge exact attempt".into());
    }
    Ok(())
}
async fn deliver(
    coordinator: &dyn Coordinator,
    operation: &str,
    id: &str,
    evidence: &Evidence,
) -> Result<(), String> {
    // Same exact serialized payload and ID on every retry; never rerun Python.
    let payload = serde_json::to_value(evidence).map_err(|_| "result encoding")?;
    for i in 0..3 {
        let started = Instant::now();
        match ack(
            coordinator,
            operation,
            id,
            &evidence.record.key,
            payload.clone(),
        )
        .await
        {
            Ok(()) => {
                if i > 0 {
                    eprintln!(
                        "worker delivery acknowledged attempt={} elapsed_ms={}",
                        i + 1,
                        started.elapsed().as_millis()
                    );
                }
                return Ok(());
            }
            Err(error) => {
                let category = if error == "coordinator did not acknowledge exact attempt" {
                    "acknowledgement_rejected"
                } else {
                    renewal_category(&error)
                };
                eprintln!(
                    "worker delivery attempt={} category={} elapsed_ms={}",
                    i + 1,
                    category,
                    started.elapsed().as_millis()
                );
            }
        }
        if i < 2 {
            tokio::time::sleep(Duration::from_millis(200 * (i + 1))).await;
        }
    }
    Err("result acknowledgement unavailable; preserve journal".into())
}

// Never log arbitrary coordinator strings, request payloads, or researcher data.
fn renewal_category(error: &str) -> &'static str {
    match error {
        "bridge_http_400" => "http_400",
        "bridge_http_401" => "http_401",
        "bridge_http_403" => "http_403",
        "bridge_http_409" => "http_409",
        "bridge_http_429" => "http_429",
        "bridge_http_503" => "http_503",
        "bridge_http_other" => "http_other",
        "bridge_socket_timeout" => "socket_timeout",
        "bridge_tls_error" => "tls_error",
        "bridge_io_error" => "bridge_io_error",
        "bridge_invalid_data" => "bridge_invalid_data",
        "bridge_terminated" => "bridge_terminated",
        "coordinator RPC timed out" => "rpc_timeout",
        "lease binding or duration invalid" => "invalid_lease_binding",
        "missing ownership grant" => "missing_ownership",
        "lease safety margin exhausted" => "margin_exhausted",
        "lease expired" => "lease_expired",
        "execution deadline exceeds ownership deadline" => "invalid_split_deadline",
        "invalid coordinator reply" | "invalid coordinator response" => "invalid_reply",
        _ => "bridge_or_lease_failure",
    }
}

/// Returns independent monotonic deadlines.
///
/// Ownership is mandatory and is never inferred from the execution grant.
/// An expired execution grant does not invalidate a still-valid ownership grant.
async fn renew(
    coordinator: &dyn Coordinator,
    key: &Key,
    id: &str,
    margin: Duration,
) -> Result<(Lease, Option<Instant>, Instant), String> {
    let sent = Instant::now();
    let lease: Lease = decode(coordinator.call(message("renew", id, json!(key))).await?)?;

    let ownership_deadline = lease.ownership_deadline(key, id, sent, margin)?;

    let execution_deadline = if lease.directive == Directive::RunAllowed {
        match lease.deadline(key, id, sent, margin) {
            Ok(deadline) => Some(deadline),
            Err(error) => {
                eprintln!(
                    "worker renewal computation grant unavailable category={}",
                    renewal_category(&error)
                );
                None
            }
        }
    } else {
        None
    };

    if execution_deadline.is_some_and(|deadline| deadline > ownership_deadline) {
        return Err("execution deadline exceeds ownership deadline".into());
    }

    Ok((lease, execution_deadline, ownership_deadline))
}
fn retryable_renewal_error(error: &str) -> bool {
    matches!(
        error,
        "bridge_socket_timeout"
            | "coordinator RPC timed out"
            | "bridge_http_429"
            | "bridge_http_503"
    )
}

async fn renew_with_retry(
    coordinator: &dyn Coordinator,
    key: &Key,
    id: &str,
    margin: Duration,
    request_deadline: Instant,
    guard: &LeaseGuard,
) -> Result<(Lease, Option<Instant>, Instant), String> {
    let error = match renew(coordinator, key, id, margin).await {
        Ok(grant) => return Ok(grant),
        Err(error) => error,
    };

    // Authentication, protocol, fencing and invalid authority
    // errors must never enter the transient retry path.
    if !retryable_renewal_error(&error)
        || guard.execution_deadline().is_none()
        || guard.ownership_lost()
        || Instant::now() >= request_deadline
    {
        return Err(error);
    }

    eprintln!(
        "worker renewal retry=1 category={} remaining_budget_ms={}",
        renewal_category(&error),
        request_deadline
            .saturating_duration_since(Instant::now())
            .as_millis()
    );

    tokio::time::sleep(Duration::from_millis(100)).await;

    // Do not dispatch a retry after computation authority
    // has expired or been irreversibly revoked.
    if guard.execution_deadline().is_none()
        || guard.ownership_lost()
        || Instant::now() >= request_deadline
    {
        return Err(error);
    }

    // Reuse the exact request ID. The coordinator will replay
    // the original receipt rather than issue another grant.
    let response = tokio::time::timeout_at(
        tokio::time::Instant::from_std(request_deadline),
        renew(coordinator, key, id, margin),
    )
    .await
    .map_err(|_| "coordinator RPC timed out".to_owned())?;

    if response.is_ok() {
        eprintln!("worker renewal retry=1 response=received");
    }

    response
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
struct StopAck {
    request_id: String,
    key: Key,
    directive_state_revision: u64,
    accepted: bool,
}
async fn acknowledge_stop(
    coordinator: &dyn Coordinator,
    key: &Key,
    id: &str,
    d: &StopDirective,
) -> Result<(), String> {
    let request = message(
        "stopAck",
        id,
        json!({"key":key,"directiveStateRevision":d.state_revision}),
    );
    for _ in 0..2 {
        if let Ok(value) = coordinator.call(request.clone()).await
            && let Ok(reply) = decode::<StopAck>(value)
            && reply.request_id == id
            && reply.key == *key
            && reply.directive_state_revision == d.state_revision
            && reply.accepted
        {
            return Ok(());
        }
    }
    Err("stop acknowledgement mismatch".into())
}

/// Execution authority and resource ownership are independent.
///
/// Losing permission to compute stops Python, but verified native cleanup may
/// continue until the separately granted ownership deadline expires.
pub async fn run_attempt(
    runtime: &NativeRuntime,
    coordinator: &dyn Coordinator,
    settings: &Settings,
    job: &Job,
    id: &str,
    shutdown: &AtomicBool,
) -> Evidence {
    run_attempt_with_journal(runtime, coordinator, settings, job, id, shutdown, None).await
}

async fn run_attempt_with_journal(
    runtime: &NativeRuntime,
    coordinator: &dyn Coordinator,
    settings: &Settings,
    job: &Job,
    id: &str,
    shutdown: &AtomicBool,
    journal: Option<Arc<Journal>>,
) -> Evidence {
    let margin = Duration::from_millis(settings.margin_ms);
    let first = renew(coordinator, &job.key, &format!("{id}-lease-0"), margin).await;

    let (lease, initial_execution_deadline, initial_ownership_deadline) = match first {
        Ok(grant) => grant,
        Err(error) => {
            eprintln!(
                "worker renewal sequence=0 category={}",
                renewal_category(&error)
            );
            return Evidence::unlaunched(job.record(), "LeaseUnavailable", true);
        }
    };

    // No computation is admitted under STOP_ONLY or FINALIZE_ONLY.
    if lease.directive != Directive::RunAllowed {
        let mut evidence = Evidence::unlaunched(job.record(), "StoppedBeforePreparation", false);

        evidence.control_signal = Some(
            match lease.directive {
                Directive::StopOnly => "CoordinatorStopBeforePreparation",
                Directive::FinalizeOnly => "CoordinatorFinalizeBeforePreparation",
                Directive::RunAllowed => unreachable!(),
            }
            .into(),
        );

        evidence.stop_directive = lease.stop_directive.clone();

        if let Some(d) = lease.stop_directive
            && !matches!(
                tokio::time::timeout_at(
                    tokio::time::Instant::from_std(initial_ownership_deadline),
                    acknowledge_stop(
                        coordinator,
                        &job.key,
                        &format!("{id}-stop-{}", d.state_revision),
                        &d,
                    )
                )
                .await,
                Ok(Ok(()))
            )
        {
            evidence.requires_reconciliation = true;
            evidence.outcome = "ReconciliationRequired".into();
        }

        return evidence.observe_no_allocation();
    }

    let Some(initial_execution_deadline) = initial_execution_deadline else {
        return Evidence::unlaunched(job.record(), "StoppedBeforePreparation", false)
            .observe_no_allocation();
    };

    let Ok(mut guard) =
        LeaseGuard::new_split(Some(initial_execution_deadline), initial_ownership_deadline)
    else {
        return Evidence::unlaunched(job.record(), "LeaseUnavailable", true);
    };

    if let Some(journal) = journal {
        guard.bind_launch_journal(journal, job.record());
    }

    // This fixed policy deadline is not extended by lease renewal.
    let policy_deadline = Instant::now() + Duration::from_secs(120);

    let (finished, mut completion) = oneshot::channel::<()>();

    let mut stop: Option<StopDirective> = None;
    let mut start_acked = false;

    let mut execution_deadline = Some(initial_execution_deadline);
    let mut ownership_deadline = initial_ownership_deadline;
    let mut last_execution_deadline = Some(initial_execution_deadline);

    let mut execution_revoked = false;
    let mut coordinator_revoked = false;
    let mut authority_fault = false;

    // Independent lease monitor.
    let monitor = async {
        let mut seq = 1u64;

        loop {
            if shutdown.load(Ordering::Acquire) {
                guard.stop();
                execution_revoked = true;
            }

            // Ownership expiry is terminal for native cleanup authority.
            if guard.ownership_lost() {
                authority_fault = true;
                break;
            }

            // Execution expiry is irreversible, but does not erase ownership.
            if guard.lost() {
                guard.stop();
                execution_revoked = true;
            }

            let renewal_deadline = if guard.stopped() || execution_revoked {
                ownership_deadline
            } else {
                execution_deadline.unwrap_or(ownership_deadline)
            };

            let wake = (Instant::now() + Duration::from_millis(settings.heartbeat_ms))
                .min(renewal_deadline);

            tokio::select! {
                _ = &mut completion => break,
                _ = tokio::time::sleep_until(
                    tokio::time::Instant::from_std(wake)
                ) => {}
            }

            if shutdown.load(Ordering::Acquire) {
                guard.stop();
                execution_revoked = true;
            }

            if guard.ownership_lost() {
                authority_fault = true;
                break;
            }

            if guard.lost() {
                guard.stop();
                execution_revoked = true;
            }

            // A start observation is acknowledged only while execution authority
            // remains valid. Failure stops computation but preserves ownership.
            if settings.observed_run_acceptance
                && !start_acked
                && !guard.stopped()
                && !execution_revoked
                && let Some(observed) = guard.start_observation()
            {
                let Some(start_deadline) = last_execution_deadline else {
                    guard.stop();
                    execution_revoked = true;
                    execution_deadline = None;
                    continue;
                };

                let reply = tokio::time::timeout_at(
                    tokio::time::Instant::from_std(start_deadline),
                    ack(
                        coordinator,
                        "progress",
                        &format!("{id}-running"),
                        &job.key,
                        json!({"key":job.key,"phase":"Running","observation":observed}),
                    ),
                )
                .await;

                if matches!(reply, Ok(Ok(()))) {
                    start_acked = true;
                } else {
                    guard.stop();
                    execution_revoked = true;
                    execution_deadline = None;
                    last_execution_deadline = None;
                    authority_fault = true;
                }
            }

            // Once execution is stopped, renewal is bounded by ownership rather
            // than by the already-revoked execution deadline.
            let request_deadline = if guard.stopped() || execution_revoked {
                ownership_deadline
            } else {
                execution_deadline.unwrap_or(ownership_deadline)
            };

            let request_id = format!("{id}-lease-{seq}");
            let renewal_started = Instant::now();
            let remaining_budget_ms = request_deadline
                .saturating_duration_since(renewal_started)
                .as_millis();

            let reply = tokio::select! {
                _ = &mut completion => break,
                response = tokio::time::timeout_at(
                    tokio::time::Instant::from_std(request_deadline),
                    renew_with_retry(
                                    coordinator,
                                    &job.key,
                                    &request_id,
                                    margin,
                                    request_deadline,
                                    &guard,
                                ),
                ) => response,
            };

            // Diagnostic-only: inspect the response without changing its ownership,
            // sequence advancement, deadline, or fail-closed handling below.
            match &reply {
                Err(_) => eprintln!(
                    "worker renewal sequence={seq} category=authority_deadline_timeout elapsed_ms={} budget_ms={remaining_budget_ms}",
                    renewal_started.elapsed().as_millis()
                ),
                Ok(Err(error)) => eprintln!(
                    "worker renewal sequence={seq} category={} elapsed_ms={} budget_ms={remaining_budget_ms}",
                    renewal_category(error),
                    renewal_started.elapsed().as_millis()
                ),
                Ok(Ok(_)) => {}
            }
            match reply {
                Ok(Ok((lease, next_execution_deadline, next_ownership_deadline))) => {
                    // A lost response must not skip the coordinator's next exact
                    // renewal sequence. Replaying the same ID uses its original cap.
                    seq += 1;
                    if lease.directive != Directive::RunAllowed {
                        // Coordinator revocation is sticky.
                        coordinator_revoked = true;
                        guard.stop();
                        execution_revoked = true;
                        execution_deadline = None;
                        last_execution_deadline = None;

                        let mut new_stop = None;

                        if let Some(d) = lease.stop_directive {
                            if let Some(old) = &stop {
                                if old != &d {
                                    authority_fault = true;
                                    break;
                                }
                            } else {
                                stop = Some(d.clone());
                                new_stop = Some(d);
                            }
                        }

                        // Update only ownership authority.
                        if guard.renew_split(None, next_ownership_deadline).is_err() {
                            authority_fault = true;
                            break;
                        }

                        ownership_deadline = next_ownership_deadline;

                        if let Some(d) = new_stop
                            && !matches!(
                                tokio::time::timeout_at(
                                    tokio::time::Instant::from_std(ownership_deadline),
                                    acknowledge_stop(
                                        coordinator,
                                        &job.key,
                                        &format!("{id}-stop-{}", d.state_revision),
                                        &d,
                                    ),
                                )
                                .await,
                                Ok(Ok(()))
                            )
                        {
                            authority_fault = true;
                            break;
                        }
                    } else if coordinator_revoked {
                        // Never accept RUN_ALLOWED after a coordinator stop/finalize.
                        authority_fault = true;
                        break;
                    } else if guard.stopped() || execution_revoked {
                        // Local shutdown or execution expiry can renew ownership,
                        // but cannot restore computation permission.
                        if guard.renew_split(None, next_ownership_deadline).is_err() {
                            authority_fault = true;
                            break;
                        }

                        ownership_deadline = next_ownership_deadline;
                        execution_deadline = None;
                        last_execution_deadline = None;
                    } else if let Some(next_execution_deadline) = next_execution_deadline {
                        if guard
                            .renew_split(Some(next_execution_deadline), next_ownership_deadline)
                            .is_ok()
                        {
                            execution_deadline = Some(next_execution_deadline);
                            last_execution_deadline = Some(next_execution_deadline);
                            ownership_deadline = next_ownership_deadline;
                        } else {
                            eprintln!(
                                "worker renewal sequence={} category=local_guard_rejected",
                                seq - 1
                            );
                            // Execution renewal cannot revive expired authority.
                            // Preserve only a separately valid ownership renewal.
                            guard.stop();
                            execution_revoked = true;
                            execution_deadline = None;
                            last_execution_deadline = None;

                            if guard.renew_split(None, next_ownership_deadline).is_err() {
                                authority_fault = true;
                                break;
                            }

                            ownership_deadline = next_ownership_deadline;
                        }
                    } else {
                        // The execution grant has consumed its safety margin.
                        // The independent ownership grant may still be usable.
                        guard.stop();
                        execution_revoked = true;
                        execution_deadline = None;
                        last_execution_deadline = None;

                        if guard.renew_split(None, next_ownership_deadline).is_err() {
                            authority_fault = true;
                            break;
                        }

                        ownership_deadline = next_ownership_deadline;
                    }
                }
                _ => {
                    // Failed or late renewal cannot extend either deadline.
                    // Stop computation and retry ownership renewal under the
                    // previously received ownership grant.
                    guard.stop();
                    execution_revoked = true;
                    execution_deadline = None;
                    last_execution_deadline = None;

                    if guard.ownership_lost() {
                        authority_fault = true;
                        break;
                    }
                }
            }
        }
        if authority_fault {
            guard.stop();
        }
    };

    // The native runtime retains responsibility for termination and verified
    // cleanup. It receives the same split guard used by the lease monitor.
    let work = async {
        if shutdown.load(Ordering::Acquire) {
            guard.stop();
        }

        let result = runtime.execute(job, &guard, policy_deadline).await;

        let _ = finished.send(());
        result
    };

    let (mut result, ()) = tokio::join!(work, monitor);

    // A short script may complete between heartbeat ticks. Commit its running
    // observation only if execution authority is still valid.
    if settings.observed_run_acceptance
        && !start_acked
        && !guard.stopped()
        && !guard.lost()
        && !execution_revoked
        && let Some(last_deadline) = last_execution_deadline
        && let Some(observed) = guard.start_observation()
    {
        let reply = tokio::time::timeout_at(
            tokio::time::Instant::from_std(last_deadline),
            ack(
                coordinator,
                "progress",
                &format!("{id}-running"),
                &job.key,
                json!({"key":job.key,"phase":"Running","observation":observed}),
            ),
        )
        .await;

        if matches!(reply, Ok(Ok(()))) {
            start_acked = true;
        } else {
            guard.stop();
            authority_fault = true;
        }
    }

    if settings.observed_run_acceptance
        && ((result.gate_released
            && (!start_acked
                || result.process_start_observation.is_none()
                || result.process_exit_observation.is_none()))
            // The two-stage launcher can be cancelled after resource allocation
            // but before source authorization. Observed settlement requires an
            // accepted start; only fenced recovery can settle this case.
            || (!result.gate_released
                && result.sandbox_removed
                && result.source_disposed
                && result.never_allocated != Some(true)))
    {
        result.requires_reconciliation = true;
        result.outcome = "ReconciliationRequired".into();
    }

    result.stop_directive = stop;

    if guard.ownership_lost() || authority_fault {
        result.outcome = "ReconciliationRequired".into();
        result.requires_reconciliation = true;
        result.control_signal = Some(
            if guard.ownership_lost() {
                "OwnershipAuthorityLost"
            } else {
                "CoordinationAuthorityUnverified"
            }
            .into(),
        );
    } else if guard.lost() {
        // Execution authority expired, but ownership may still have permitted
        // verified termination and cleanup.
        result.control_signal = Some("ExecutionAuthorityExpired".into());
    } else if guard.stopped() {
        result.control_signal = Some(
            if coordinator_revoked {
                "CoordinatorStopOrFinalize"
            } else if shutdown.load(Ordering::Acquire) {
                "ServiceShutdown"
            } else if execution_revoked {
                "ExecutionRenewalUnavailable"
            } else {
                "CoordinatorOrServiceStop"
            }
            .into(),
        );

        if result.outcome == "Cancelled" {
            result.outcome = "StoppedByControl".into();
        }

        // A locally enforced stop after renewal transport failure is not a
        // researcher cancellation. Preserve independently committed stops.
        if result.control_signal.as_deref() == Some("ExecutionRenewalUnavailable")
            && result.stop_directive.is_none()
            && result.outcome == "StoppedByControl"
            && matches!(result.stop_reason.as_deref(), None | Some("UserCancelled"))
        {
            result.stop_reason = Some("InfrastructureFailure".into());
        }
    }

    // Never retain or send workspace bytes for unsuccessful, stopped or
    // uncertain runs. A late coordinator stop still wins on server settlement.
    if result.outcome != "Succeeded" || result.requires_reconciliation ||
        result.stop_directive.is_some() || result.control_signal.is_some() || !result.source_disposed {
        result.workspace_tar_hex = None;
    }
    result
}

/// Output candidates are sent only after trustworthy local capture, in a
/// deterministic per-attempt order. The private coordinator maps them into QEC
/// publication; this is not a full process/terminal report mapper.
async fn send_delivery(coordinator: &dyn Coordinator, d: &Delivery) -> Result<(), String> {
    if d.operation == "result" {
        for report in super::report_batch::output_reports(&d.evidence)? {
            let id = report["reportId"].as_str().ok_or("report identity")?;
            let mut accepted = false;
            for _ in 0..3 {
                let request = message(
                    "outputReport",
                    id,
                    json!({"key":d.evidence.record.key,"report":report}),
                );
                if let Ok(reply) = coordinator.call(request).await
                    && reply["requestId"] == id
                    && reply["key"] == json!(d.evidence.record.key)
                    && reply["reportId"] == report["reportId"]
                    && reply["reportSequence"] == report["reportSequence"]
                    && reply["accepted"] == true
                {
                    accepted = true;
                    break;
                }
            }
            if !accepted {
                return Err("ordered output report acknowledgement unavailable".into());
            }
        }
    }
    deliver(coordinator, &d.operation, &d.request_id, &d.evidence).await
}

// Restricted local single-slot pilot: only exact acknowledged uncertain
// deliveries with the supported preparation-cancellation or cleaned-attempt
// evidence may enter fenced in-process recovery.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum AttemptCompletion {
    Verified,
    FencedPreparationCancellation,
    FencedCleanedReconciliation,
    Unresolved,
}

fn is_preparation_cancellation(evidence: &Evidence) -> bool {
    evidence.record.key.fence_generation == 1
        && evidence.requires_reconciliation
        && evidence.outcome == "PreparationFailed"
        && evidence.control_signal.as_deref() == Some("CoordinatorStopOrFinalize")
        && evidence
            .stop_directive
            .as_ref()
            .is_some_and(|d| d.valid() && d.reason == "USER_CANCELLED")
        && !evidence.gate_released
        && evidence.never_allocated.is_none()
        && !evidence.sandbox_removed
        && !evidence.source_disposed
        && evidence.process_start_observation.is_none()
        && evidence.process_exit_observation.is_none()
        && evidence.process_exit_code.is_none()
        && evidence.cleanup_observation.is_none()
        && evidence.capture_status == "Unavailable"
        && evidence.observed_bytes == 0
        && evidence.captured_bytes == 0
        && evidence.stdout.is_empty()
        && evidence.stderr.is_empty()
}

// A cleaned attempt may still lack authoritative historical process evidence.
// Only a durable, acknowledged reconciliation delivery is eligible; neither
// these booleans nor the local journal can release capacity. Startup recovery
// must obtain the exact fenced grant and independently verify host inventory.
fn is_cleaned_reconciliation(evidence: &Evidence) -> bool {
    evidence.record.key.fence_generation == 1
        && evidence.requires_reconciliation
        && evidence.outcome == "ReconciliationRequired"
        && evidence.sandbox_removed
        && evidence.source_disposed
        && evidence.never_allocated != Some(true)
        && match evidence.control_signal.as_deref() {
            None => evidence.stop_directive.is_none(),
            Some("CoordinatorStopOrFinalize") => evidence
                .stop_directive
                .as_ref()
                .is_some_and(|directive| directive.valid()),
            _ => false,
        }
}

fn classify_completion(
    evidence: &Evidence,
    accepted: bool,
    journal_completed: bool,
) -> AttemptCompletion {
    if accepted && !evidence.requires_reconciliation && journal_completed {
        AttemptCompletion::Verified
    } else if accepted && !journal_completed && is_preparation_cancellation(evidence) {
        AttemptCompletion::FencedPreparationCancellation
    } else if accepted && !journal_completed && is_cleaned_reconciliation(evidence) {
        AttemptCompletion::FencedCleanedReconciliation
    } else {
        AttemptCompletion::Unresolved
    }
}

// The M05 coordinator ownership lease is bounded to 15 seconds. Wait
// beyond that bound, but never treat elapsed local time as recovery
// authority: recovery() still requires the coordinator's exact grant.
const EARLY_CANCEL_RECOVERY_WAIT: Duration = Duration::from_secs(16);

// Retrying an idle environment observation is safe only before a claim intent
// exists. A fresh request ID supersedes any unconsumed preflight; no attempt,
// reservation, or maintenance grant is used until a new reply validates.
// Never use this retry policy for claim, renewal, stop, result, or recovery.
#[derive(Default)]
struct IdleSyncRetry {
    consecutive_failures: u32,
    retry_at: Option<Instant>,
}

impl IdleSyncRetry {
    fn retryable(error: &str) -> bool {
        matches!(
            error,
            "bridge_http_429"
                | "bridge_http_503"
                | "bridge_http_other"
                | "bridge_socket_timeout"
                | "bridge_io_error"
                | "coordinator RPC timed out"
        )
    }

    fn waiting(&self, now: Instant) -> bool {
        self.retry_at.is_some_and(|deadline| now < deadline)
    }

    fn failed(&mut self, error: &str, now: Instant) -> Option<Duration> {
        if !Self::retryable(error) {
            return None;
        }
        self.consecutive_failures = self.consecutive_failures.saturating_add(1);
        let seconds = (1u64 << (self.consecutive_failures - 1).min(4)).min(10);
        let delay = Duration::from_secs(seconds);
        self.retry_at = Some(now + delay);
        Some(delay)
    }

    fn recovered(&mut self) -> bool {
        let was_waiting = self.consecutive_failures != 0;
        *self = Self::default();
        was_waiting
    }
}

struct CacheMaintenance {
    plan: super::maintenance::Maintenance,
    engine: String,
    docker_config: std::path::PathBuf,
    registered: Vec<String>,
}
pub struct Worker {
    settings: Settings,
    runtime: Rc<NativeRuntime>,
    coordinator: Rc<dyn Coordinator>,
    journal: Arc<Journal>,
    maintenance: Option<CacheMaintenance>,
}
impl Worker {
    pub fn new(
        settings: Settings,
        runtime: NativeRuntime,
        coordinator: Rc<dyn Coordinator>,
        journal: Journal,
    ) -> Result<Self, String> {
        settings.validate()?;
        Ok(Self {
            settings,
            runtime: Rc::new(runtime),
            coordinator,
            journal: Arc::new(journal),
            maintenance: None,
        })
    }
    pub fn with_maintenance(
        mut self,
        plan: super::maintenance::Maintenance,
        engine: String,
        docker_config: std::path::PathBuf,
        registered: Vec<String>,
    ) -> Self {
        self.maintenance = Some(CacheMaintenance {
            plan,
            engine,
            docker_config,
            registered,
        });
        self
    }
    async fn recovery(&self, session: &str) -> Result<(), String> {
        if let Some(claim) = self.journal.pending_claim()? {
            let original = claim["requestId"]
                .as_str()
                .ok_or("claim intent missing ID")?;
            if claim["operation"] != "claim"
                || claim["payload"]["workerId"] != self.settings.worker_id
            {
                return Err("claim intent ownership mismatch".into());
            }
            let id = format!("{original}-resolve");
            let reply = self
                .coordinator
                .call(message(
                    "resolveClaim",
                    &id,
                    json!({"workerId":self.settings.worker_id,"claimId":original}),
                ))
                .await?;
            if reply["requestId"] != id
                || reply["workerId"] != self.settings.worker_id
                || reply["claimId"] != original
            {
                return Err("claim resolution identity mismatch".into());
            }
            if reply["resolved"] != true {
                // A fenced assignment returned for recovery is never dispatched.
                // Persist its original record before dropping the claim intent.
                let job: Job = decode(reply["job"].clone())?;
                job.validate(&self.settings.worker_id)?;
                let record = job.record();
                if self.journal.seen(&record.key)? {
                    if !self.journal.pending()?.contains(&record) {
                        return Err("claim recovery journal mismatch".into());
                    }
                } else {
                    self.journal.begin(&record)?;
                }
            }
            self.journal.clear_claim()?;
        }
        for (index, record) in self.journal.pending()?.into_iter().enumerate() {
            if record.key.worker_id != self.settings.worker_id {
                return Err("journal belongs to different worker".into());
            }
            let launch_stage = self.journal.launch_stage(&record.key)?;
            eprintln!("worker recovery launch_stage={launch_stage}");
            // Local markers are diagnostic only. The original coordinator
            // recovery grant and native cleanup proof remain mandatory.
            if let Some(delivery) = self.journal.delivery(&record)? {
                // An accepted ordinary result may have lost its response. Replay
                // first; never downgrade it. A failed replay is not evidence of
                // abandonment: only a separate fenced recovery grant permits cleanup.
                let replayed = send_delivery(self.coordinator.as_ref(), &delivery)
                    .await
                    .is_ok();
                if replayed && delivery.operation != "reconciliationRequired" {
                    self.journal.complete(&record.key)?;
                    continue;
                }
            }
            let id = format!("{session}-recovery-{index}");
            let sent = Instant::now();
            let response: Recovery = decode(
                self.coordinator
                    .call(message("recoverGrant", &id, json!(record)))
                    .await?,
            )?;
            if response.request_id != id
                || !response.exclusive_abandonment
                || response.remaining_ms > 120_000
                || response.job.record() != record
            {
                return Err("recovery grant invalid".into());
            }
            let usable = Duration::from_millis(response.remaining_ms)
                .checked_sub(Duration::from_millis(self.settings.margin_ms))
                .ok_or("recovery grant expired")?;
            let deadline = sent + usable;
            if deadline <= Instant::now() {
                return Err("recovery grant expired".into());
            }
            let evidence = self
                .runtime
                .recover(&record, &response.job, deadline)
                .await?;
            let delivery = Delivery {
                operation: "recovered".into(),
                request_id: format!("{id}-evidence"),
                evidence,
            };
            self.journal.stage_recovery_delivery(&delivery)?;
            send_delivery(self.coordinator.as_ref(), &delivery).await?;
            self.journal.complete(&record.key)?;
        }
        Ok(())
    }
    async fn recover_acknowledged_reconciliation(
        &self,
        key: &Key,
        shutdown: &AtomicBool,
    ) -> Result<(), String> {
        if shutdown.load(Ordering::Acquire) {
            return Err("shutdown requested before early cancellation recovery".into());
        }

        // The service holds the exclusive journal lock. All local attempt
        // tasks are joined and the sole reservation is still occupied.
        let pending = self.journal.pending()?;
        let [record] = pending.as_slice() else {
            return Err("early cancellation requires exactly one pending attempt".into());
        };

        if &record.key != key
            || self.journal.pending_claim()?.is_some()
        {
            return Err("early cancellation journal binding mismatch".into());
        }

        let delivery = self.journal.delivery(record)?
            .ok_or("missing durable reconciliation delivery")?;

        let launch_stage = self.journal.launch_stage(key)?;
        let early = is_preparation_cancellation(&delivery.evidence) && launch_stage == "unknown";
        let cleaned = is_cleaned_reconciliation(&delivery.evidence);
        if delivery.operation != "reconciliationRequired" || (!early && !cleaned) {
            return Err("reconciliation evidence not eligible".into());
        }

        if early {
            eprintln!("worker state=RecoveringEarlyCancellation execution={}", key.execution_id);
        } else {
            eprintln!("worker state=RecoveringCleanedAttempt execution={}", key.execution_id);
        }

        let deadline = Instant::now() + EARLY_CANCEL_RECOVERY_WAIT;
        while Instant::now() < deadline {
            if shutdown.load(Ordering::Acquire) {
                return Err("shutdown requested before recovery grant".into());
            }

            tokio::time::sleep(
                Duration::from_millis(250).min(deadline.saturating_duration_since(Instant::now())),
            ).await;
        }

        if shutdown.load(Ordering::Acquire) {
            return Err("shutdown requested before recovery grant".into());
        }

        // Same authenticated fenced recovery used at worker startup.
        // One fresh session, no new claim, no Python rerun, no manual cleanup.
        self.recovery(&session()?).await?;

        if !self.journal.pending()?.is_empty()
            || self.journal.pending_claim()?.is_some()
        {
            return Err("early cancellation recovery journal not settled".into());
        }

        self.runtime.verify_idle_inventory().await?;

        if early {
            eprintln!("worker early cancellation recovered execution={}", key.execution_id);
        } else {
            eprintln!("worker cleaned attempt recovered execution={}", key.execution_id);
        }
        Ok(())
    }

    /// Must run inside a Tokio LocalSet. Independent local tasks are never
    /// abandoned on ordinary cancellation or shutdown.
    pub async fn run(&self, shutdown: Rc<AtomicBool>) -> Result<(), String> {
        let session = session()?;
        eprintln!("worker state=Starting");
        if self
            .settings
            .environment_coordination_digest
            .as_ref()
            .is_some_and(|d| !self.runtime.registered(d))
        {
            return Err("environment coordination digest not in local registry".into());
        }
        self.runtime.ready().await?;
        let health_id = format!("{session}-health");
        let health: Health = decode(
            self.coordinator
                .call(message(
                    "health",
                    &health_id,
                    json!({"workerId":self.settings.worker_id}),
                ))
                .await?,
        )?;
        if health.request_id != health_id
            || health.worker_id != self.settings.worker_id
            || !health.ready
        {
            return Err("coordinator readiness rejected".into());
        }
        eprintln!("worker state=Recovering");
        self.recovery(&session).await?;
        self.runtime.verify_idle_inventory().await?;
        if shutdown.load(Ordering::Acquire) {
            return Ok(());
        }
        let mut reservations = Reservations::new(self.settings.budget.clone())?;
        let mut tasks = JoinSet::<(Key, AttemptCompletion)>::new();
        let mut sequence = 0u64;
        let mut drain = None;
        let mut fault = false;
        let mut wanted: Option<String> = None;
        let mut idle_sync_retry = IdleSyncRetry::default();
        let mut tick = tokio::time::interval(Duration::from_millis(self.settings.poll_ms));
        tick.set_missed_tick_behavior(tokio::time::MissedTickBehavior::Delay);
        eprintln!("worker state=Ready capacity={}", reservations.free());
        loop {
            if (shutdown.load(Ordering::Acquire) || fault) && drain.is_none() {
                eprintln!("worker state=Draining");
                shutdown.store(true, Ordering::Release);
                drain = Some(Instant::now() + Duration::from_millis(self.settings.drain_ms));
            }
            if let Some(deadline) = drain {
                if tasks.is_empty() {
                    break;
                }
                if Instant::now() >= deadline {
                    return Err(
                        "drain deadline elapsed; pending journal retained for recovery".into(),
                    );
                }
            }
            tokio::select! {
                completion=tasks.join_next(),if !tasks.is_empty()=>{
                    match completion {
                        Some(Ok((key, outcome))) => {
                            let verified = match outcome {
                                AttemptCompletion::Verified => true,
                                AttemptCompletion::FencedPreparationCancellation
                                | AttemptCompletion::FencedCleanedReconciliation
                                    if self.settings.observed_run_acceptance
                                        && self.settings.environment_coordination_digest.is_some()
                                        && self.settings.budget.slots == 1
                                        && tasks.is_empty()
                                        && reservations.active() == 1
                                        && !reservations.uncertain()
                                        && drain.is_none()
                                        && !fault
                                        && !shutdown.load(Ordering::Acquire) =>
                                {
                                    match self.recover_acknowledged_reconciliation(&key, &shutdown).await {
                                        Ok(()) => true,
                                        Err(_) => {
                                            eprintln!("worker fault operation=fenced_recovery category=unresolved; preserve journal");
                                            false
                                        }
                                    }
                                }
                                _ => false,
                            };

                            reservations.finish(&key, verified);

                            if !verified {
                                eprintln!("worker fault operation=attempt_completion category=unverified; preserve journal");
                                fault = true;
                            } else if matches!(outcome, AttemptCompletion::FencedPreparationCancellation | AttemptCompletion::FencedCleanedReconciliation) {
                                eprintln!("worker state=Ready capacity={}", reservations.free());
                            }
                        }
                        Some(Err(_)) => {
                            eprintln!("worker fault operation=attempt_task category=join_failed; preserve journal");
                            fault = true;
                        }
                        None => {}
                    }
                },
                _=tick.tick()=>{
                    if drain.is_some()||shutdown.load(Ordering::Acquire)||reservations.free()==0{continue;}
                    // Pause new claims until every admitted attempt has a durable acknowledgement.
                    // No cache mutation overlaps a source reservation, sandbox or uncertain claim.
                    if let Some(digest)=wanted.as_ref(){
                        if !tasks.is_empty() || reservations.active()!=0 || reservations.environment_users(digest)!=0{continue;}
                        let Some(m) = self.maintenance.as_ref() else {
                            eprintln!("worker fault operation=cache_prepare category=maintenance_missing");
                            fault = true;
                            continue;
                        };
                        if !self.journal.pending()?.is_empty() || self.journal.pending_claim()?.is_some() {
                            eprintln!("worker fault operation=cache_prepare category=journal_unresolved");
                            fault = true;
                            continue;
                        }
                        self.runtime.verify_idle_inventory().await?;
                        m.plan.run_selected(&m.engine,&m.docker_config,&m.registered,Some(digest)).await?;
                        self.runtime.verify_environment(digest).await?;
                        self.runtime.verify_idle_inventory().await?;
                        eprintln!("worker cache ready digest={digest}");wanted=None;continue;
                    }
                    sequence+=1;let id=format!("{session}-claim-{sequence}");
                    if let Some(digest) = self.settings.environment_coordination_digest.as_ref() {
                        // Pilot grants only one physical attempt. Never perform a cache
                        // mutation while a reservation, journal entry or claim is unresolved.
                        if !tasks.is_empty() || reservations.active() != 0 { continue; }
                        if !self.journal.pending()?.is_empty() || self.journal.pending_claim()?.is_some() || reservations.uncertain() {
                            eprintln!("worker fault operation=environmentSync category=unresolved_local_authority");
                            fault = true;
                            continue;
                        }
                        if idle_sync_retry.waiting(Instant::now()) {
                            continue;
                        }
                        self.runtime.verify_idle_inventory().await?;
                        let inventory = self.runtime.environment_inventory(&self.settings.worker_id,digest,self.maintenance.is_some()).await?;
                        let sync_id = format!("{id}-environment");
                        let sync_request = message("environmentSync",&sync_id,json!(inventory));
                        let reply = match self.coordinator.call(sync_request).await.and_then(decode::<EnvironmentSyncReply>) {
                            Ok(reply) => reply,
                            Err(error) => {
                                let category = renewal_category(&error);
                                // No claim intent has been written and no local
                                // work exists. Back off, then observe a fresh
                                // inventory under a fresh preflight request ID.
                                if let Some(delay) = idle_sync_retry.failed(&error, Instant::now()) {
                                    eprintln!(
                                        "worker state=WaitingForCoordinator operation=environmentSync category={category} retry_ms={}",
                                        delay.as_millis()
                                    );
                                } else {
                                    eprintln!("worker fault operation=environmentSync category={category}");
                                    fault = true;
                                }
                                continue;
                            }
                        };
                        if reply.validate(&sync_id,&inventory).is_err() {
                            eprintln!("worker fault operation=environmentSync category=invalid_reply_binding");
                            fault = true;
                            continue;
                        }
                        if idle_sync_retry.recovered() {
                            eprintln!("worker state=Ready capacity={} coordinator_recovered=true", reservations.free());
                        }
                        if shutdown.load(Ordering::Acquire) { continue; }
                        if let Some(selected) = reply.prepare_digest {
                            let Some(m) = self.maintenance.as_ref() else {
                                eprintln!("worker fault operation=environmentSync category=maintenance_missing");
                                fault = true;
                                continue;
                            };
                            // Selected digest is locally registered, verified and missing.
                            // Existing maintenance validates locks and exclusive cache ownership.
                            self.runtime.verify_idle_inventory().await?;
                            m.plan.run_selected(&m.engine,&m.docker_config,&m.registered,Some(&selected)).await?;
                            self.runtime.verify_environment(&selected).await?;
                            self.runtime.verify_idle_inventory().await?;
                            eprintln!("worker preclaim environment ready digest={selected}");
                            continue;
                        }
                        if !reply.claim_allowed { continue; }
                    }
                    let mut capabilities=vec!["python-entrypoint","process-output","cancellation"];
                    if self.settings.observed_run_acceptance { capabilities.push("observed-process-v1"); }
                    let request=message("claim",&id,json!({"workerId":self.settings.worker_id,"freeSlots":reservations.free(),"capabilities":capabilities}));
                    if self.journal.begin_claim(&request).is_err() {
                        eprintln!("worker fault operation=claim category=journal_begin_failed");
                        fault = true;
                        continue;
                    }
                    let mut response = self.coordinator.call(request.clone()).await.and_then(decode::<Claim>);
                    if let Err(error) = &response {
                        eprintln!("worker claim retry category={}", renewal_category(error));
                        response = self.coordinator.call(request).await.and_then(decode::<Claim>);
                    }
                    let claim = match response {
                        Ok(claim) => claim,
                        Err(error) => {
                            eprintln!("worker fault operation=claim category={}; preserve claim journal", renewal_category(&error));
                            fault = true;
                            continue;
                        }
                    };
                    if claim.request_id != id {
                        eprintln!("worker fault operation=claim category=invalid_reply_binding; preserve claim journal");
                        fault = true;
                        continue;
                    }
                    let Some(job) = claim.job else {
                        if self.journal.clear_claim().is_err() {
                            eprintln!("worker fault operation=claim category=journal_clear_failed");
                            fault = true;
                        }
                        continue;
                    };
                    if self.settings.environment_coordination_digest.as_ref().is_some_and(|d| d != &job.environment_digest) {
                        eprintln!("worker fault operation=claim category=environment_mismatch; preserve claim journal");
                        fault = true;
                        continue;
                    }
                    let key=job.key.clone();
                    // Do not acknowledge a malformed or foreign identity as our attempt.
                    if key.identity().is_err() || key.worker_id != self.settings.worker_id {
                        eprintln!("worker fault operation=claim category=foreign_or_invalid_identity; preserve claim journal");
                        fault = true;
                        continue;
                    }
                    let seen = match self.journal.seen(&key) {
                        Ok(v) => v,
                        Err(_) => {
                            eprintln!("worker fault operation=claim category=journal_read_failed");
                            fault = true;
                            continue;
                        }
                    };
                    if seen {
                        eprintln!("worker fault operation=claim category=duplicate_attempt; preserve claim journal");
                        fault = true;
                        continue;
                    }
                    let reason=if shutdown.load(Ordering::Acquire){Some("WorkerDraining")}else if job.validate(&self.settings.worker_id).is_err(){Some("InvalidAssignment")}else if !self.runtime.has_environment(&job.environment_digest){
                        if self.settings.environment_coordination_digest.is_none()&&self.maintenance.is_some()&&self.runtime.registered(&job.environment_digest){wanted=Some(job.environment_digest.clone());}
                        Some("EnvironmentNotReady")
                    }else if !reservations.reserve_environment(&key,&job.researcher_id,&job.environment_digest){Some("CapacityUnavailable")}else{None};
                    if let Some(reason) = reason {
                        if let Err(error) = ack(self.coordinator.as_ref(),"decline",&format!("{id}-decline"),&key,json!({"key":key,"reason":reason})).await {
                            eprintln!("worker fault operation=decline category={}; preserve claim journal", renewal_category(&error));
                            fault = true;
                        } else if self.journal.clear_claim().is_err() {
                            eprintln!("worker fault operation=decline category=journal_clear_failed");
                            fault = true;
                        }
                        continue;
                    }
                    if self.journal.begin(&job.record()).is_err() || self.journal.clear_claim().is_err() {
                        eprintln!("worker fault operation=claim category=attempt_journal_unresolved");
                        reservations.finish(&key,false);
                        fault = true;
                        continue;
                    }
                    eprintln!("worker admitted execution={} attempt={} fence={}",key.execution_id,key.attempt_id,key.fence_generation);
                    let runtime=self.runtime.clone();let coordinator=self.coordinator.clone();let journal=self.journal.clone();let shutdown=shutdown.clone();let settings=self.settings.clone();
                    tasks.spawn_local(async move{
                        let admitted_at=Instant::now();
                        let progress=ack(coordinator.as_ref(),"progress",&format!("{id}-preparing"),&key,json!({"key":key,"phase":"Preparing"})).await;
                        let evidence=if progress.is_ok(){run_attempt_with_journal(&runtime,coordinator.as_ref(),&settings,&job,&id,&shutdown,Some(journal.clone())).await}else{Evidence::unlaunched(job.record(),"ProgressAuthorityUnavailable",true)};
                        eprintln!("worker finished execution={} attempt={} outcome={}",key.execution_id,key.attempt_id,evidence.outcome);
                        let operation=if evidence.requires_reconciliation{"reconciliationRequired"}else{"result"};
                        let reconciliation=evidence.requires_reconciliation;
                        let delivery=Delivery{operation:operation.into(),request_id:format!("{id}-result"),evidence};
                        let durable=journal.clone();let staged=delivery.clone();
                        let saved=matches!(tokio::task::spawn_blocking(move||durable.stage_delivery(&staged)).await,Ok(Ok(())));
                        let accepted=saved&&send_delivery(coordinator.as_ref(),&delivery).await.is_ok();
                        let completed_key=key.clone();
                        let verified=accepted&&!reconciliation&&matches!(tokio::task::spawn_blocking(move||journal.complete(&completed_key)).await,Ok(Ok(())));
                        eprintln!("worker attempt_elapsed_ms={} verified={verified}",admitted_at.elapsed().as_millis());
                        let completion = classify_completion(
                            &delivery.evidence,
                            accepted,
                            verified,
                        );
                        (key, completion)
                    });
                }
            }
        }
        eprintln!(
            "worker state=Stopped active={} uncertain={}",
            reservations.active(),
            reservations.uncertain()
        );
        if fault || reservations.uncertain() {
            Err("worker stopped with unresolved authority or resource evidence".into())
        } else {
            Ok(())
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::worker::contracts::Record;
    use std::{cell::RefCell, future::Future, pin::Pin};

    #[test]
    fn idle_sync_retry_backs_off_and_recovers() {
        let mut retry = IdleSyncRetry::default();
        let now = Instant::now();
        assert!(!retry.waiting(now));
        for expected_seconds in [1, 2, 4, 8, 10, 10] {
            let delay = retry.failed("bridge_io_error", now).unwrap();
            assert_eq!(delay, Duration::from_secs(expected_seconds));
            assert!(retry.waiting(now));
            assert!(!retry.waiting(now + delay));
        }
        assert!(retry.recovered());
        assert!(!retry.waiting(now));
        assert!(!retry.recovered());
        assert_eq!(
            retry.failed("coordinator RPC timed out", now),
            Some(Duration::from_secs(1))
        );
    }

    #[test]
    fn idle_sync_retry_only_allows_known_unavailability() {
        for error in [
            "bridge_http_429",
            "bridge_http_503",
            "bridge_http_other",
            "bridge_socket_timeout",
            "bridge_io_error",
            "coordinator RPC timed out",
        ] {
            assert!(IdleSyncRetry::retryable(error), "{error}");
        }
        let mut retry = IdleSyncRetry::default();
        let now = Instant::now();
        for error in [
            "bridge_http_400",
            "bridge_http_401",
            "bridge_http_403",
            "bridge_http_409",
            "bridge_tls_error",
            "bridge_invalid_data",
            "invalid coordinator reply",
            "invalid coordinator response",
            "unknown error",
        ] {
            assert_eq!(retry.failed(error, now), None, "{error}");
        }
        assert!(!retry.waiting(now));
        assert!(!retry.recovered());
    }

    struct RetryCoordinator {
        requests: RefCell<Vec<Value>>,
    }
    impl Coordinator for RetryCoordinator {
        fn call(
            &self,
            request: Value,
        ) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
            Box::pin(async move {
                let mut requests = self.requests.borrow_mut();
                requests.push(request.clone());
                if requests.len() == 1 {
                    return Err("lost acknowledgement".into());
                }
                Ok(
                    json!({"requestId":request["requestId"],"key":request["payload"]["record"]["key"],"accepted":true}),
                )
            })
        }
    }

    #[tokio::test]
    async fn result_retries_identical_payload() {
        let c = RetryCoordinator {
            requests: RefCell::new(vec![]),
        };
        let record = Record {
            key: Key {
                execution_id: "e".into(),
                attempt_id: "a".into(),
                worker_id: "w".into(),
                fence_generation: 1,
            },
            researcher_id: "u".into(),
            revision_id: "r".into(),
            source_digest: "d".into(),
            environment_digest: "d".into(),
            entry_id: "main".into(),
            entry_path: "main.py".into(),
        };
        let evidence = Evidence::unlaunched(record, "StoppedBeforePreparation", false);
        deliver(&c, "result", "stable", &evidence).await.unwrap();
        let requests = c.requests.borrow();
        assert_eq!(requests.len(), 2);
        assert_eq!(requests[0], requests[1]);
    }

    struct StaticCoordinator {
        reply: Value,
    }
    impl Coordinator for StaticCoordinator {
        fn call(
            &self,
            _request: Value,
        ) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
            let reply = self.reply.clone();
            Box::pin(async move { Ok(reply) })
        }
    }

    fn lease_key() -> Key {
        Key {
            execution_id: "execution".into(),
            attempt_id: "attempt".into(),
            worker_id: "worker".into(),
            fence_generation: 1,
        }
    }

    fn interrupted_preparation() -> Evidence {
        let record = Record {
            key: lease_key(),
            researcher_id: "researcher".into(),
            revision_id: "revision".into(),
            source_digest: "digest".into(),
            environment_digest: "environment".into(),
            entry_id: "main".into(),
            entry_path: "main.py".into(),
        };

        let mut evidence = Evidence::unlaunched(record, "PreparationFailed", true);

        evidence.control_signal = Some("CoordinatorStopOrFinalize".into());
        evidence.stop_directive = Some(StopDirective {
            reason: "USER_CANCELLED".into(),
            requested_at: "2026-12-22T20:19:58Z".into(),
            state_revision: 3,
        });

        evidence
    }

    #[test]
    fn early_cancel_recovers_only_after_acknowledged_uncertain_delivery() {
        let evidence = interrupted_preparation();

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::FencedPreparationCancellation
        );

        assert_eq!(
            classify_completion(&evidence, false, false),
            AttemptCompletion::Unresolved
        );

        assert_eq!(
            classify_completion(&evidence, true, true),
            AttemptCompletion::Unresolved
        );
    }

    #[test]
    fn early_cancel_rejects_missing_or_different_stop_authority() {
        let mut evidence = interrupted_preparation();
        evidence.stop_directive = None;

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::Unresolved
        );

        let mut evidence = interrupted_preparation();
        evidence.stop_directive.as_mut().unwrap().reason = "DEADLINE_EXCEEDED".into();

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::Unresolved
        );

        let mut evidence = interrupted_preparation();
        evidence.control_signal = Some("OwnershipAuthorityLost".into());

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::Unresolved
        );
    }

    #[test]
    fn early_cancel_rejects_launch_or_non_preparation_evidence() {
        let mut evidence = interrupted_preparation();
        evidence.gate_released = true;

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::Unresolved
        );

        let mut evidence = interrupted_preparation();
        evidence.outcome = "ReconciliationRequired".into();

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::Unresolved
        );

        let mut evidence = interrupted_preparation();
        evidence.record.key.fence_generation = 2;

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::Unresolved
        );
    }

    #[test]
    fn cleaned_reconciliation_requires_ack_and_both_cleanup_observations() {
        let mut evidence = interrupted_preparation();
        evidence.outcome = "ReconciliationRequired".into();
        evidence.sandbox_removed = true;
        evidence.source_disposed = true;
        assert_eq!(classify_completion(&evidence, true, false), AttemptCompletion::FencedCleanedReconciliation);
        assert_eq!(classify_completion(&evidence, false, false), AttemptCompletion::Unresolved);
        assert_eq!(classify_completion(&evidence, true, true), AttemptCompletion::Unresolved);
        evidence.source_disposed = false;
        assert_eq!(classify_completion(&evidence, true, false), AttemptCompletion::Unresolved);
        evidence.source_disposed = true;
        evidence.control_signal = Some("OwnershipAuthorityLost".into());
        assert_eq!(classify_completion(&evidence, true, false), AttemptCompletion::Unresolved);
    }

    #[test]
    fn cleaned_unobserved_launch_can_recover_without_inventing_history() {
        let mut evidence = interrupted_preparation();
        evidence.outcome = "ReconciliationRequired".into();
        evidence.gate_released = true;
        evidence.sandbox_removed = true;
        evidence.source_disposed = true;
        evidence.control_signal = None;
        evidence.stop_directive = None;
        assert_eq!(classify_completion(&evidence, true, false), AttemptCompletion::FencedCleanedReconciliation);
        evidence.record.key.fence_generation = 2;
        assert_eq!(classify_completion(&evidence, true, false), AttemptCompletion::Unresolved);
    }

    #[test]
    fn ordinary_verified_completion_is_unchanged() {
        let record = interrupted_preparation().record;
        let evidence = Evidence::unlaunched(record, "StoppedBeforePreparation", false);

        assert_eq!(
            classify_completion(&evidence, true, true),
            AttemptCompletion::Verified
        );

        assert_eq!(
            classify_completion(&evidence, true, false),
            AttemptCompletion::Unresolved
        );
    }

    #[tokio::test]
    async fn renewal_preserves_ownership_when_execution_grant_is_exhausted() {
        let key = lease_key();
        let lease = Lease {
            key: key.clone(),
            request_id: "renew-1".into(),
            remaining_ms: 250,
            ownership_remaining_ms: Some(15_000),
            directive: Directive::RunAllowed,
            stop_directive: None,
        };
        let coordinator = StaticCoordinator {
            reply: serde_json::to_value(lease).unwrap(),
        };

        let (_, execution_deadline, ownership_deadline) =
            renew(&coordinator, &key, "renew-1", Duration::from_millis(500))
                .await
                .unwrap();

        assert!(execution_deadline.is_none());
        assert!(ownership_deadline > Instant::now());
    }

    #[tokio::test]
    async fn renewal_rejects_missing_independent_ownership_grant() {
        let key = lease_key();
        let lease = Lease {
            key: key.clone(),
            request_id: "renew-2".into(),
            remaining_ms: 15_000,
            ownership_remaining_ms: None,
            directive: Directive::RunAllowed,
            stop_directive: None,
        };
        let coordinator = StaticCoordinator {
            reply: serde_json::to_value(lease).unwrap(),
        };

        assert!(
            renew(&coordinator, &key, "renew-2", Duration::from_millis(500),)
                .await
                .is_err()
        );
    }

    struct LostRenewalThenReplay {
        requests: RefCell<Vec<Value>>,
        reply: Value,
    }

    impl Coordinator for LostRenewalThenReplay {
        fn call(
            &self,
            request: Value,
        ) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
            Box::pin(async move {
                let mut requests = self.requests.borrow_mut();
                requests.push(request);
                if requests.len() == 1 {
                    Err("injected renewal response loss".into())
                } else {
                    Ok(self.reply.clone())
                }
            })
        }
    }

    #[tokio::test]
    async fn i5_lost_renewal_replay_cannot_revive_stopped_computation() {
        let key = lease_key();
        let id = "i5-lease-3";
        let grant = Lease {
            key: key.clone(),
            request_id: id.into(),
            remaining_ms: 8_000,
            ownership_remaining_ms: Some(12_000),
            directive: Directive::RunAllowed,
            stop_directive: None,
        };
        let coordinator = LostRenewalThenReplay {
            requests: RefCell::new(Vec::new()),
            reply: serde_json::to_value(grant).unwrap(),
        };
        let now = Instant::now();
        let guard = LeaseGuard::new_split(
            Some(now + Duration::from_secs(3)),
            now + Duration::from_secs(5),
        )
        .unwrap();
        let permit = guard.permit();
        let ownership = guard.ownership_permit();
        let margin = Duration::from_millis(500);
        assert!(renew(&coordinator, &key, id, margin).await.is_err());
        guard.stop();
        let (_, execution, cleanup) = renew(&coordinator, &key, id, margin).await.unwrap();
        assert!(execution.is_some());
        assert!(guard.renew_split(execution, cleanup).is_err());
        guard.renew_split(None, cleanup).unwrap();
        assert!(guard.stopped());
        assert_eq!(permit.deadline(), None);
        assert_eq!(ownership.deadline(), Some(cleanup));
        assert!(!guard.ownership_lost());
        let requests = coordinator.requests.borrow();
        assert_eq!(requests.len(), 2);
        assert_eq!(requests[0], requests[1]);
    }

    #[tokio::test]
    async fn i5_rejects_wrong_fence_or_renewal_identity() {
        let key = lease_key();
        for (wrong_key, wrong_id) in [(true, false), (false, true)] {
            let mut grant = Lease {
                key: key.clone(),
                request_id: "i5-lease-4".into(),
                remaining_ms: 5_000,
                ownership_remaining_ms: Some(10_000),
                directive: Directive::RunAllowed,
                stop_directive: None,
            };
            if wrong_key {
                grant.key.fence_generation = 2;
            }
            if wrong_id {
                grant.request_id = "i5-lease-5".into();
            }
            let coordinator = StaticCoordinator {
                reply: serde_json::to_value(grant).unwrap(),
            };
            assert!(
                renew(&coordinator, &key, "i5-lease-4", Duration::from_millis(500))
                    .await
                    .is_err()
            );
        }
    }
    struct RenewalRetryCoordinator {
        requests: RefCell<Vec<Value>>,
        responses: RefCell<std::collections::VecDeque<Result<Value, String>>>,
    }

    impl Coordinator for RenewalRetryCoordinator {
        fn call(
            &self,
            request: Value,
        ) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
            Box::pin(async move {
                self.requests.borrow_mut().push(request);

                self.responses
                    .borrow_mut()
                    .pop_front()
                    .expect("unexpected renewal request")
            })
        }
    }

    #[test]
    fn r2_retry_categories_are_restricted() {
        for error in [
            "bridge_socket_timeout",
            "coordinator RPC timed out",
            "bridge_http_429",
            "bridge_http_503",
        ] {
            assert!(retryable_renewal_error(error));
        }

        for error in [
            "bridge_http_400",
            "bridge_http_401",
            "bridge_http_403",
            "bridge_http_409",
            "bridge_tls_error",
            "bridge_invalid_data",
            "invalid coordinator reply",
            "lease binding or duration invalid",
            "lease expired",
            "missing ownership grant",
            "unknown error",
        ] {
            assert!(!retryable_renewal_error(error));
        }
    }

    #[tokio::test]
    async fn r2_transient_timeout_replays_exact_renewal() {
        let key = lease_key();
        let id = "r2-lease-13";

        let lease = Lease {
            key: key.clone(),
            request_id: id.into(),
            remaining_ms: 10_000,
            ownership_remaining_ms: Some(12_000),
            directive: Directive::RunAllowed,
            stop_directive: None,
        };

        let coordinator = RenewalRetryCoordinator {
            requests: RefCell::new(Vec::new()),
            responses: RefCell::new(
                [
                    Err("bridge_socket_timeout".into()),
                    Ok(serde_json::to_value(lease).unwrap()),
                ]
                .into_iter()
                .collect(),
            ),
        };

        let now = Instant::now();
        let deadline = now + Duration::from_secs(5);

        let guard = LeaseGuard::new_split(Some(deadline), now + Duration::from_secs(8)).unwrap();

        let (_, execution, ownership) = renew_with_retry(
            &coordinator,
            &key,
            id,
            Duration::from_millis(500),
            deadline,
            &guard,
        )
        .await
        .unwrap();

        // Receiving a reply does not independently renew the guard.
        assert_eq!(guard.execution_deadline(), Some(deadline));

        guard.renew_split(execution, ownership).unwrap();

        assert!(!guard.stopped());
        assert!(!guard.lost());

        let requests = coordinator.requests.borrow();

        assert_eq!(requests.len(), 2);
        assert_eq!(requests[0], requests[1]);
    }

    #[tokio::test]
    async fn r2_permanent_rejection_is_not_retried() {
        let key = lease_key();

        let coordinator = RenewalRetryCoordinator {
            requests: RefCell::new(Vec::new()),
            responses: RefCell::new([Err("bridge_http_409".into())].into_iter().collect()),
        };

        let now = Instant::now();
        let deadline = now + Duration::from_secs(5);

        let guard = LeaseGuard::new_split(Some(deadline), now + Duration::from_secs(8)).unwrap();

        assert!(
            renew_with_retry(
                &coordinator,
                &key,
                "r2-rejected",
                Duration::from_millis(500),
                deadline,
                &guard,
            )
            .await
            .is_err()
        );

        assert_eq!(coordinator.requests.borrow().len(), 1);
    }

    #[tokio::test]
    async fn r2_persistent_timeout_is_bounded() {
        let key = lease_key();

        let coordinator = RenewalRetryCoordinator {
            requests: RefCell::new(Vec::new()),
            responses: RefCell::new(
                [
                    Err("bridge_socket_timeout".into()),
                    Err("bridge_socket_timeout".into()),
                ]
                .into_iter()
                .collect(),
            ),
        };

        let now = Instant::now();
        let deadline = now + Duration::from_secs(5);

        let guard = LeaseGuard::new_split(Some(deadline), now + Duration::from_secs(8)).unwrap();

        assert!(
            renew_with_retry(
                &coordinator,
                &key,
                "r2-persistent",
                Duration::from_millis(500),
                deadline,
                &guard,
            )
            .await
            .is_err()
        );

        assert_eq!(coordinator.requests.borrow().len(), 2);
        assert_eq!(guard.execution_deadline(), Some(deadline));
    }

    #[tokio::test]
    async fn r2_revoked_computation_cannot_retry_execution() {
        let key = lease_key();

        let coordinator = RenewalRetryCoordinator {
            requests: RefCell::new(Vec::new()),
            responses: RefCell::new([Err("bridge_socket_timeout".into())].into_iter().collect()),
        };

        let now = Instant::now();
        let deadline = now + Duration::from_secs(5);

        let guard = LeaseGuard::new_split(Some(deadline), now + Duration::from_secs(8)).unwrap();

        guard.stop();

        assert!(
            renew_with_retry(
                &coordinator,
                &key,
                "r2-revoked",
                Duration::from_millis(500),
                deadline,
                &guard,
            )
            .await
            .is_err()
        );

        assert_eq!(coordinator.requests.borrow().len(), 1);
        assert!(guard.stopped());
        assert!(guard.execution_deadline().is_none());
    }
}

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
        if ack(
            coordinator,
            operation,
            id,
            &evidence.record.key,
            payload.clone(),
        )
        .await
        .is_ok()
        {
            return Ok(());
        }
        if i < 2 {
            tokio::time::sleep(Duration::from_millis(200 * (i + 1))).await;
        }
    }
    Err("result acknowledgement unavailable; preserve journal".into())
}
async fn renew(
    coordinator: &dyn Coordinator,
    key: &Key,
    id: &str,
    margin: Duration,
) -> Result<(Lease, Instant), String> {
    let sent = Instant::now();
    let lease: Lease = decode(coordinator.call(message("renew", id, json!(key))).await?)?;
    let deadline = lease.deadline(key, id, sent, margin)?;
    Ok((lease, deadline))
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

/// The lease timer is independent of Tokio. Renewals may extend its monotonic
/// window but cannot revive expired authority or extend the fixed policy limit.
/// The native gate sees the same sticky cancellation flag as the watchdog.
pub async fn run_attempt(
    runtime: &NativeRuntime,
    coordinator: &dyn Coordinator,
    settings: &Settings,
    job: &Job,
    id: &str,
    shutdown: &AtomicBool,
) -> Evidence {
    let margin = Duration::from_millis(settings.margin_ms);
    let first = renew(coordinator, &job.key, &format!("{id}-lease-0"), margin).await;
    let Ok((lease, initial_deadline)) = first else {
        return Evidence::unlaunched(job.record(), "LeaseUnavailable", true);
    };
    if lease.directive != Directive::RunAllowed {
        let mut evidence = Evidence::unlaunched(job.record(), "StoppedBeforePreparation", false);
        evidence.control_signal = Some("CoordinatorStopBeforePreparation".into());
        evidence.stop_directive = lease.stop_directive.clone();
        if let Some(d) = lease.stop_directive
            && !matches!(
                tokio::time::timeout_at(
                    tokio::time::Instant::from_std(initial_deadline),
                    acknowledge_stop(
                        coordinator,
                        &job.key,
                        &format!("{id}-stop-{}", d.state_revision),
                        &d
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
    let Ok(guard) = LeaseGuard::new(initial_deadline) else {
        return Evidence::unlaunched(job.record(), "LeaseUnavailable", true);
    };
    let policy_deadline = Instant::now() + Duration::from_secs(120);
    let (finished, mut completion) = oneshot::channel::<()>();
    let mut stop: Option<StopDirective> = None;
    let mut start_acked = false;
    let mut last_deadline = initial_deadline;
    let monitor = async {
        let mut deadline = initial_deadline;
        let mut seq = 1u64;
        loop {
            let wake =
                (Instant::now() + Duration::from_millis(settings.heartbeat_ms)).min(deadline);
            tokio::select! { _=&mut completion=>break, _=tokio::time::sleep_until(tokio::time::Instant::from_std(wake))=>{} }
            if shutdown.load(Ordering::Acquire) {
                guard.stop();
            }
            if guard.lost() {
                guard.lose();
                break;
            }
            if settings.observed_run_acceptance
                && !start_acked
                && let Some(observed) = guard.start_observation()
            {
                let reply = tokio::time::timeout_at(
                    tokio::time::Instant::from_std(deadline),
                    ack(
                        coordinator,
                        "progress",
                        &format!("{id}-running"),
                        &job.key,
                        json!({"key":job.key,"phase":"Running","observation":observed}),
                    ),
                )
                .await;
                if !matches!(reply, Ok(Ok(()))) {
                    guard.lose();
                    break;
                }
                start_acked = true;
            }
            let request_id = format!("{id}-lease-{seq}");
            seq += 1;
            let reply = tokio::select! {_=&mut completion=>break,r=tokio::time::timeout_at(tokio::time::Instant::from_std(deadline),renew(coordinator,&job.key,&request_id,margin))=>r};
            match reply {
                Ok(Ok((lease, next))) => {
                    if lease.directive != Directive::RunAllowed {
                        guard.stop();
                    }
                    if guard.renew(next).is_err() {
                        guard.lose();
                        break;
                    }
                    deadline = next;
                    last_deadline = next;
                    if let Some(d) = lease.stop_directive {
                        if let Some(old) = &stop {
                            if old != &d {
                                guard.lose();
                                break;
                            }
                        } else {
                            stop = Some(d.clone());
                            let result = tokio::time::timeout_at(
                                tokio::time::Instant::from_std(deadline),
                                acknowledge_stop(
                                    coordinator,
                                    &job.key,
                                    &format!("{id}-stop-{}", d.state_revision),
                                    &d,
                                ),
                            )
                            .await;
                            if !matches!(result, Ok(Ok(()))) {
                                guard.lose();
                                break;
                            }
                        }
                    } else if stop.is_some()
                        || (guard.stopped()
                            && lease.directive == Directive::RunAllowed
                            && !shutdown.load(Ordering::Acquire))
                    {
                        guard.lose();
                        break;
                    }
                }
                _ => {
                    guard.lose();
                    break;
                }
            }
        }
    };
    let work = async {
        if shutdown.load(Ordering::Acquire) {
            guard.stop();
        }
        let result = runtime.execute(job, &guard, policy_deadline).await;
        let _ = finished.send(());
        result
    };
    let (mut result, ()) = tokio::join!(work, monitor);
    // If a short (but observed) script completed between heartbeat ticks, commit
    // its running observation before sending any result. Never invent a start.
    if settings.observed_run_acceptance
        && !start_acked
        && !guard.lost()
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
        if !matches!(reply, Ok(Ok(()))) {
            guard.lose();
        }
    }
    if settings.observed_run_acceptance
        && result.gate_released
        && (result.process_start_observation.is_none() || result.process_exit_observation.is_none())
    {
        result.requires_reconciliation = true;
        result.outcome = "ReconciliationRequired".into();
    }
    result.stop_directive = stop;
    if guard.lost() {
        result.outcome = "ReconciliationRequired".into();
        result.requires_reconciliation = true;
        result.control_signal = Some("CoordinationAuthorityLost".into());
    } else if guard.stopped() {
        result.control_signal = Some("CoordinatorOrServiceStop".into());
        if result.outcome == "Cancelled" {
            result.outcome = "StoppedByControl".into();
        }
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
        let mut tasks = JoinSet::<(Key, bool)>::new();
        let mut sequence = 0u64;
        let mut drain = None;
        let mut fault = false;
        let mut wanted: Option<String> = None;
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
                    match completion {Some(Ok((key,verified)))=>{reservations.finish(&key,verified);if !verified{fault=true;}},Some(Err(_))=>{fault=true;},None=>{}}
                },
                _=tick.tick()=>{
                    if drain.is_some()||shutdown.load(Ordering::Acquire)||reservations.free()==0{continue;}
                    // Pause new claims until every admitted attempt has a durable acknowledgement.
                    // No cache mutation overlaps a source reservation, sandbox or uncertain claim.
                    if let Some(digest)=wanted.as_ref(){
                        if !tasks.is_empty() || reservations.active()!=0 || reservations.environment_users(digest)!=0{continue;}
                        let Some(m)=self.maintenance.as_ref() else{fault=true;continue;};
                        if !self.journal.pending()?.is_empty() || self.journal.pending_claim()?.is_some(){fault=true;continue;}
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
                        if !self.journal.pending()?.is_empty() || self.journal.pending_claim()?.is_some() { fault=true; continue; }
                        self.runtime.verify_idle_inventory().await?;
                        let inventory = self.runtime.environment_inventory(&self.settings.worker_id,digest,self.maintenance.is_some()).await?;
                        let sync_id = format!("{id}-environment");
                        let sync_request = message("environmentSync",&sync_id,json!(inventory));
                        let mut sync = self.coordinator.call(sync_request.clone()).await.and_then(decode::<EnvironmentSyncReply>);
                        if sync.is_err() { sync = self.coordinator.call(sync_request).await.and_then(decode::<EnvironmentSyncReply>); }
                        let Ok(reply) = sync else { fault=true; continue; };
                        if reply.validate(&sync_id,&inventory).is_err() { fault=true; continue; }
                        if shutdown.load(Ordering::Acquire) { continue; }
                        if let Some(selected) = reply.prepare_digest {
                            let Some(m) = self.maintenance.as_ref() else { fault=true; continue; };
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
                    if self.journal.begin_claim(&request).is_err(){fault=true;continue;}
                    let mut response=self.coordinator.call(request.clone()).await.and_then(decode::<Claim>);
                    if response.is_err(){response=self.coordinator.call(request).await.and_then(decode::<Claim>);}
                    let Ok(claim)=response else{fault=true;continue;};if claim.request_id!=id{fault=true;continue;}let Some(job)=claim.job else{if self.journal.clear_claim().is_err(){fault=true;}continue;};
                    if self.settings.environment_coordination_digest.as_ref().is_some_and(|d| d != &job.environment_digest) { fault=true; continue; }
                    let key=job.key.clone();
                    // Do not acknowledge a malformed or foreign identity as our attempt.
                    if key.identity().is_err()||key.worker_id!=self.settings.worker_id{fault=true;continue;}
                    let seen=match self.journal.seen(&key){Ok(v)=>v,Err(_)=>{fault=true;continue;}};
                    if seen{fault=true;continue;}
                    let reason=if shutdown.load(Ordering::Acquire){Some("WorkerDraining")}else if job.validate(&self.settings.worker_id).is_err(){Some("InvalidAssignment")}else if !self.runtime.has_environment(&job.environment_digest){
                        if self.settings.environment_coordination_digest.is_none()&&self.maintenance.is_some()&&self.runtime.registered(&job.environment_digest){wanted=Some(job.environment_digest.clone());}
                        Some("EnvironmentNotReady")
                    }else if !reservations.reserve_environment(&key,&job.researcher_id,&job.environment_digest){Some("CapacityUnavailable")}else{None};
                    if let Some(reason)=reason{if ack(self.coordinator.as_ref(),"decline",&format!("{id}-decline"),&key,json!({"key":key,"reason":reason})).await.is_err() || self.journal.clear_claim().is_err(){fault=true;}continue;}
                    if self.journal.begin(&job.record()).is_err()||self.journal.clear_claim().is_err(){reservations.finish(&key,false);fault=true;continue;}
                    eprintln!("worker admitted execution={} attempt={} fence={}",key.execution_id,key.attempt_id,key.fence_generation);
                    let runtime=self.runtime.clone();let coordinator=self.coordinator.clone();let journal=self.journal.clone();let shutdown=shutdown.clone();let settings=self.settings.clone();
                    tasks.spawn_local(async move{
                        let admitted_at=Instant::now();
                        let progress=ack(coordinator.as_ref(),"progress",&format!("{id}-preparing"),&key,json!({"key":key,"phase":"Preparing"})).await;
                        let evidence=if progress.is_ok(){run_attempt(&runtime,coordinator.as_ref(),&settings,&job,&id,&shutdown).await}else{Evidence::unlaunched(job.record(),"ProgressAuthorityUnavailable",true)};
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
                        (key,verified)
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
}

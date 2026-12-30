//! Adapter over the E/D runtime. Never launches Docker directly.
use super::contracts::{CleanupObservation, EnvironmentInventory, Evidence, Job, Record};
use crate::runtime::{
    dependency_environment::{DependencyBinding, DependencyLock},
    docker_engine::verify_engine,
    docker_image::verify_image,
    docker_transport::{
        DockerTransport, SourcePreparationPhase,
        recovery::{RecoveryRequest, reconcile_attempt},
    },
    owned_script_attempt::OwnedScriptAttempt,
    reconciliation::{ParentState, ProcessState, RecoveryAuthority, RecoveryGrant},
    sandbox_specification::{
        ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
        EnvironmentIdentity, LaunchRequest, REQUIRED_CAPABILITIES, STANDARD_SCRIPT_LIMITS, MARKET_SCRIPT_LIMITS, MARKET_DATASET_POLICY,
        SourceSelection,
    },
    source_archive::{ArchiveMetadata, validate_source_archive},
    validated_workspace::validate_workspace_paths,
    workspace_manifest::validate_workspace_hierarchy,
};
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::{
    collections::BTreeMap,
    fs,
    io::Read,
    path::{Path, PathBuf},
    sync::atomic::Ordering,
    time::{Duration, Instant},
};

pub fn read_bounded(path: &Path, max: usize) -> Result<Vec<u8>, String> {
    let metadata = fs::symlink_metadata(path).map_err(|e| e.to_string())?;
    if !metadata.is_file() || metadata.len() > max as u64 {
        return Err("invalid trusted file".into());
    }
    let mut bytes = Vec::new();
    fs::File::open(path)
        .map_err(|e| e.to_string())?
        .take(max as u64 + 1)
        .read_to_end(&mut bytes)
        .map_err(|e| e.to_string())?;
    if bytes.len() > max {
        return Err("trusted file size exceeded".into());
    }
    Ok(bytes)
}
#[derive(Debug, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct EnvironmentConfig {
    pub digest: String,
    pub image_id: String,
    pub python_version: String,
    pub base_reference: String,
    pub lock_path: Option<PathBuf>,
    pub receipt_path: Option<PathBuf>,
}
struct RegisteredEnvironment {
    base: ApprovedEnvironment,
    reference: String,
    paths: Option<(PathBuf, PathBuf)>,
}
pub struct NativeRuntime {
    transport: DockerTransport,
    engine_id: String,
    provisioner_image_id: String,
    owner_uid: u32,
    environments: BTreeMap<String, RegisteredEnvironment>,
    lazy: bool,
    preparation: tokio::sync::Semaphore,
}
fn err<E: std::fmt::Display>(e: E) -> String {
    e.to_string()
}
impl NativeRuntime {
    pub fn new(
        transport: DockerTransport,
        engine_id: String,
        provisioner_image_id: String,
        owner_uid: u32,
        configs: Vec<EnvironmentConfig>,
    ) -> Result<Self, String> {
        Self::new_with_lazy(
            transport,
            engine_id,
            provisioner_image_id,
            owner_uid,
            configs,
            false,
        )
    }
    pub fn new_with_lazy(
        transport: DockerTransport,
        engine_id: String,
        provisioner_image_id: String,
        owner_uid: u32,
        configs: Vec<EnvironmentConfig>,
        lazy: bool,
    ) -> Result<Self, String> {
        if configs.is_empty()
            || configs.len() > 64
            || !super::contracts::digest(&provisioner_image_id)
        {
            return Err("invalid runtime configuration".into());
        }
        let mut environments = BTreeMap::new();
        for config in configs {
            let env = ApprovedEnvironment::new(
                EnvironmentIdentity {
                    profile_id: ENVIRONMENT_PROFILE_ID.into(),
                    environment_id: ENVIRONMENT_ID.into(),
                    version: ENVIRONMENT_VERSION.into(),
                    digest: config.digest.clone(),
                    python_version: config.python_version,
                },
                &config.image_id,
            )
            .map_err(err)?;
            let paths = match (config.lock_path, config.receipt_path) {
                (Some(lock), Some(receipt)) if lock.is_absolute() && receipt.is_absolute() => {
                    let bytes = read_bounded(&lock, 256 * 1024)?;
                    let parsed = DependencyLock::parse(&bytes).map_err(err)?;
                    if format!("sha256:{:x}", Sha256::digest(&bytes)) != config.digest
                        || parsed.image_id != config.image_id
                        || parsed.python_version != env.identity().python_version
                    {
                        return Err("approved lock identity mismatch".into());
                    }
                    if !lazy || receipt.try_exists().map_err(err)? {
                        let binding = DependencyBinding::from_trusted_receipt(
                            &bytes,
                            &read_bounded(&receipt, 256 * 1024)?,
                        )
                        .map_err(err)?;
                        if binding.engine_id() != engine_id {
                            return Err("dependency receipt engine mismatch".into());
                        }
                        env.clone().with_dependencies(binding).map_err(err)?;
                    }
                    Some((lock, receipt))
                }
                (None, None) => None,
                _ => return Err("invalid dependency receipt paths".into()),
            };
            if environments
                .insert(
                    config.digest,
                    RegisteredEnvironment {
                        base: env,
                        reference: config.base_reference,
                        paths,
                    },
                )
                .is_some()
            {
                return Err("duplicate environment".into());
            }
        }
        Ok(Self {
            transport,
            engine_id,
            provisioner_image_id,
            owner_uid,
            environments,
            lazy,
            preparation: tokio::sync::Semaphore::new(1),
        })
    }
    pub fn registered(&self, digest: &str) -> bool {
        self.environments.contains_key(digest)
    }
    pub fn has_environment(&self, digest: &str) -> bool {
        self.load_environment(digest).is_ok()
    }
    fn load_environment(&self, digest: &str) -> Result<(ApprovedEnvironment, String), String> {
        let registered = self
            .environments
            .get(digest)
            .ok_or("environment not registered")?;
        let mut env = registered.base.clone();
        if let Some((lock, receipt)) = &registered.paths {
            let binding = DependencyBinding::from_trusted_receipt(
                &read_bounded(lock, 256 * 1024)?,
                &read_bounded(receipt, 256 * 1024)?,
            )
            .map_err(err)?;
            if binding.engine_id() != self.engine_id {
                return Err("dependency receipt engine mismatch".into());
            }
            env = env.with_dependencies(binding).map_err(err)?;
        }
        Ok((env, registered.reference.clone()))
    }
    // This observation must be made with exclusive host ownership and no active
    // attempt. Missing receipt is not the same as a malformed existing receipt.
    pub async fn environment_inventory(
        &self,
        worker_id: &str,
        digest: &str,
        maintenance_available: bool,
    ) -> Result<EnvironmentInventory, String> {
        let registered = self
            .environments
            .get(digest)
            .ok_or("environment not registered")?;
        let missing = if let Some((_, receipt)) = &registered.paths {
            !receipt.try_exists().map_err(err)?
        } else {
            false
        };
        if missing {
            if !self.lazy {
                return Err("missing receipt for eager environment".into());
            }
            verify_image(
                &self.transport,
                &self.engine_id,
                &registered.base,
                &registered.reference,
                Instant::now() + Duration::from_secs(30),
            )
            .await
            .map_err(err)?;
        } else {
            self.verify_environment(digest).await?;
        }
        Ok(EnvironmentInventory {
            worker_id: worker_id.into(),
            environment_digest: digest.into(),
            runtime_image_id: registered.base.image_id().into(),
            state: if missing { "MISSING" } else { "READY" }.into(),
            can_prepare: missing && maintenance_available,
        })
    }

    pub async fn verify_environment(&self, digest: &str) -> Result<(), String> {
        let (env, base) = self.load_environment(digest)?;
        let deadline = Instant::now() + Duration::from_secs(30);
        verify_image(&self.transport, &self.engine_id, &env, &base, deadline)
            .await
            .map_err(err)?;
        if let Some(binding) = env.dependencies() {
            self.transport
                .verify_worker_dependency(binding, deadline)
                .await?;
        }
        Ok(())
    }
    pub async fn ready(&self) -> Result<(), String> {
        let deadline = Instant::now() + Duration::from_secs(30);
        let engine = verify_engine(&self.transport, &self.engine_id, deadline)
            .await
            .map_err(err)?;
        // Initial service deployment supports the cgroupfs hierarchy used by the acceptance host.
        if engine.cgroup_driver() != "cgroupfs"
            || !Path::new("/sys/fs/cgroup/quantdesk/m05").is_dir()
        {
            return Err("required native cgroup hierarchy unavailable".into());
        }
        for (digest, registered) in &self.environments {
            if self.lazy
                && let Some((_, receipt)) = &registered.paths
                && !receipt.try_exists().map_err(err)?
            {
                verify_image(
                    &self.transport,
                    &self.engine_id,
                    &registered.base,
                    &registered.reference,
                    deadline,
                )
                .await
                .map_err(err)?;
            } else {
                self.verify_environment(digest).await?;
            }
        }
        Ok(())
    }
    pub async fn verify_idle_transport(
        transport: &DockerTransport,
        deadline: Instant,
    ) -> Result<(), String> {
        transport.verify_worker_idle_inventory(deadline).await
    }
    pub async fn verify_idle_inventory(&self) -> Result<(), String> {
        self.transport
            .verify_worker_idle_inventory(Instant::now() + Duration::from_secs(20))
            .await
    }
    fn specification(
        environment: &ApprovedEnvironment,
        job: &Job,
    ) -> Result<
        (
            crate::runtime::sandbox_specification::SandboxSpecification,
            Vec<u8>,
        ),
        String,
    > {
        job.validate(&job.key.worker_id)?;
        let archive = job.archive()?;
        let metadata = ArchiveMetadata::from_json(job.metadata.as_bytes()).map_err(err)?;
        let validated = validate_source_archive(&archive, &metadata).map_err(err)?;
        let hierarchy = validate_workspace_hierarchy(&validated).map_err(err)?;
        let workspace = validate_workspace_paths(&hierarchy).map_err(err)?;
        let inputs=job.market_datasets.as_deref().unwrap_or(&[]);
        let bindings=crate::runtime::market_datasets::bindings(inputs);
        let datasets=bindings.iter().map(serde_json::to_value).collect::<Result<Vec<_>,_>>().map_err(err)?;
        let mut spec = crate::runtime::sandbox_specification::SandboxSpecification::new(
            LaunchRequest {
                attempt: job.key.identity()?,
                mode: &job.mode,
                source: SourceSelection {
                    archive_digest: &job.source_digest,
                    entry_point_file_id: &job.entry_id,
                    entry_point_path: &job.entry_path,
                },
                environment: environment.identity(),
                resource_profile_id: &job.resource_profile_id,
                policy_version: &job.policy_version,
                limits: if job.policy_version==MARKET_DATASET_POLICY{MARKET_SCRIPT_LIMITS}else{STANDARD_SCRIPT_LIMITS},
                parameters: &serde_json::json!({}),
                datasets: &datasets,
                required_capabilities: &REQUIRED_CAPABILITIES,
            },
            environment,
            &workspace,
        )
        .map_err(err)?;
        spec.bind_working_directory(&workspace, job.working_directory.as_deref().unwrap_or("")).map_err(err)?;
        Ok((spec, archive))
    }
    pub fn validate_job(&self, job: &Job) -> Result<(), String> {
        let (env, _) = self.load_environment(&job.environment_digest)?;
        Self::specification(&env, job).map(|_| ())
    }
    pub async fn execute(
        &self,
        job: &Job,
        lease: &super::lease_guard::LeaseGuard,
        hard_deadline: Instant,
    ) -> Evidence {
        let result = self.execute_inner(job, lease, hard_deadline).await;
        // All early non-allocating returns in execute_inner are made before a
        // native mutation, or after the existing source owner proves no mutation.
        result.observe_no_allocation()
    }
    async fn execute_inner(
        &self,
        job: &Job,
        lease: &super::lease_guard::LeaseGuard,
        hard_deadline: Instant,
    ) -> Evidence {
        let cancel = lease.cancellation();
        let record = job.record();
        let Ok(transport) = self.transport.for_attempt(lease) else {
            return Evidence::unlaunched(record, "StoppedBeforePreparation", false);
        };
        if cancel.load(Ordering::Acquire) || Instant::now() >= hard_deadline {
            return Evidence::unlaunched(record, "StoppedBeforePreparation", false);
        }
        let Ok((env, base)) = self.load_environment(&job.environment_digest) else {
            return Evidence::unlaunched(record, "EnvironmentNotReady", false);
        };
        // One source preparation slot, distinct from execution reservations. Wait
        // without blocking renewal; cancellation while waiting allocates nothing.
        let acquire = self.preparation.acquire();
        tokio::pin!(acquire);
        let permit = loop {
            if cancel.load(Ordering::Acquire) || Instant::now() >= hard_deadline {
                return Evidence::unlaunched(record, "StoppedBeforePreparation", false);
            }
            tokio::select! {
                result=&mut acquire=>match result {Ok(p)=>break p,Err(_)=>return Evidence::unlaunched(record,"PreparationUnavailable",false)},
                _=tokio::time::sleep(Duration::from_millis(100))=>{}
            }
        };
        let owned_job = job.clone();
        let owned_env = env.clone();
        let Ok(Ok((spec, archive))) =
            tokio::task::spawn_blocking(move || Self::specification(&owned_env, &owned_job)).await
        else {
            return Evidence::unlaunched(record, "InvalidAssignment", false);
        };
        if cancel.load(Ordering::Acquire) || Instant::now() >= hard_deadline {
            return Evidence::unlaunched(record, "StoppedBeforePreparation", false);
        }

        let Ok(mut attempt) = OwnedScriptAttempt::new(
            &spec,
            &env,
            &base,
            &self.engine_id,
            &self.provisioner_image_id,
        ) else {
            return Evidence::unlaunched(record, "InfrastructureFailure", false);
        };
        if attempt
            .prepare_market(
                &transport,
                job.metadata.as_bytes(),
                &archive,
                job.market_datasets.as_deref().unwrap_or(&[]),
                cancel,
                hard_deadline.min(Instant::now() + Duration::from_secs(60)),
            )
            .await
            .is_err()
        {
            return Evidence::unlaunched(
                record,
                "PreparationFailed",
                attempt.source().requires_reconciliation()
                    || !matches!(
                        attempt.source().phase(),
                        SourcePreparationPhase::Reserved
                            | SourcePreparationPhase::RejectedBeforeMutation
                    ),
            );
        }
        drop(permit);
        let Ok(mut execution) = attempt.claim_execution() else {
            return Evidence::unlaunched(record, "ReconciliationRequired", true);
        };
        if execution.bind_gate_lease(lease.permit()).is_err() {
            return Evidence::unlaunched(record, "ReconciliationRequired", true);
        }
        let execution_deadline = hard_deadline
            .min(Instant::now() + Duration::from_millis(STANDARD_SCRIPT_LIMITS.wall_time_ms));
        let cleanup_deadline = execution_deadline + Duration::from_secs(90);
        let run = execution
            .run(
                &transport,
                self.owner_uid,
                cancel,
                execution_deadline,
                cleanup_deadline,
            )
            .await;
        let mut evidence = {
            let local = execution.execution_result();
            let out = local.output;
            Evidence {
                record,
                outcome: format!("{:?}", local.outcome),
                stop_reason: local.stop_reason.map(|v| format!("{v:?}")),
                control_signal: None,
                stop_directive: None,
                process_exit_code: local.process_exit_code,
                oom_killed: local.oom_killed,
                gate_released: local.gate_release_acknowledged,
                never_allocated: None,
                sandbox_removed: local.sandbox_removed,
                source_disposed: false,
                requires_reconciliation: local.requires_reconciliation || run.is_err(),
                capture_status: format!("{:?}", local.capture_status),
                stdout: out
                    .map(|o| o.stdout().text().into_owned())
                    .unwrap_or_default(),
                stderr: out
                    .map(|o| o.stderr().text().into_owned())
                    .unwrap_or_default(),
                observed_bytes: out.map_or(0, |o| o.observed_bytes()),
                captured_bytes: out.map_or(0, |o| o.captured_bytes()),
                cpu_usage_usec: local.resources.and_then(|r| {
                    r.final_report.last_snapshot.map(|s| {
                        s.counters
                            .cpu
                            .usage_usec
                            .saturating_sub(r.baseline.counters.cpu.usage_usec)
                    })
                }),
                memory_last_bytes: local.resources.and_then(|r| {
                    r.final_report
                        .last_snapshot
                        .map(|s| s.counters.memory_current_bytes)
                }),
                stdout_observed_bytes: out.map_or(0, |o| o.stdout().observed_bytes()),
                stderr_observed_bytes: out.map_or(0, |o| o.stderr().observed_bytes()),
                stdout_captured_bytes: out.map_or(0, |o| o.stdout().bytes().len()),
                stderr_captured_bytes: out.map_or(0, |o| o.stderr().bytes().len()),
                capture_issue: out.and_then(|o| o.issue().map(|i| format!("{i:?}"))),
                runtime_image_id: Some(local.runtime_image_id.into()),
                cleanup_observation: None,
                process_start_observation: local.process_start_observation.cloned(),
                process_exit_observation: local.process_exit_observation.cloned(),
                workspace_tar_hex: None,
            }
        };
        if spec.native_workspace() && evidence.outcome == "Succeeded" &&
            !evidence.requires_reconciliation && execution.can_dispose_source() {
            // Capture is independent of process stdout. Failure leaves no candidate;
            // terminal settlement records that publication was unavailable.
            match execution.collect_workspace(&transport, Instant::now() + Duration::from_secs(15)).await {
                Ok(bytes) => {
                    use std::fmt::Write;
                    let mut hex = String::with_capacity(bytes.len() * 2);
                    for byte in bytes { write!(&mut hex, "{byte:02x}").expect("writing to String"); }
                    evidence.workspace_tar_hex = Some(hex);
                }
                Err(_) => eprintln!("worker native workspace capture unavailable"),
            }
        }
        if execution.can_dispose_source()
            && execution
                .dispose_source(&transport, Instant::now() + Duration::from_secs(30))
                .await
                .is_ok()
        {
            evidence.source_disposed = true;
        }
        if !evidence.source_disposed
            || !evidence.sandbox_removed
            || evidence.requires_reconciliation
        {
            evidence.requires_reconciliation = true;
            evidence.outcome = "ReconciliationRequired".into();
        } else {
            // The runtime has verified sandbox closure and explicit source disposal.
            // This is an observation time, not Docker FinishedAt or Python exit time.
            evidence.cleanup_observation = CleanupObservation::now("OWNED_RESOURCES_REMOVED");
        }
        evidence
    }
    /// Called only after independently authorized abandonment and exclusive host ownership.
    pub async fn recover(
        &self,
        record: &Record,
        job: &Job,
        deadline: Instant,
    ) -> Result<Evidence, String> {
        if job.record() != *record {
            return Err("recovery assignment substitution".into());
        }
        let (environment, base) = self.load_environment(&job.environment_digest)?;
        let (spec, _) = Self::specification(&environment, job)?;
        let report = reconcile_attempt(
            &self.transport,
            RecoveryRequest {
                specification: &spec,
                approved_environment: &environment,
                expected_base_reference: &base,
                provisioner_image_id: &self.provisioner_image_id,
                engine_id: &self.engine_id,
                owner_uid: self.owner_uid,
            },
            RecoveryAuthority::Abandoned(RecoveryGrant::new(
                spec.attempt().clone(),
                self.engine_id.clone(),
                deadline,
                true,
            )),
            deadline,
        )
        .await
        .map_err(err)?;
        let a = report.after.state;
        if report.after.keeper.is_some() || a.execution != ProcessState::Absent
            || a.stage != ProcessState::Absent
            || a.verify != ProcessState::Absent
            || a.parent != ParentState::Absent
            || a.source_present
        {
            return Err("recovery absence not established".into());
        }
        let mut evidence = Evidence::unlaunched(record.clone(), "RecoveredAfterWorkerLoss", false);
        evidence.capture_status = "Unavailable".into();
        evidence.never_allocated = None;
        evidence.sandbox_removed = true;
        evidence.source_disposed = true;
        evidence.cleanup_observation = CleanupObservation::now("RECOVERY_INVENTORY_ABSENT");
        Ok(evidence)
    }
}

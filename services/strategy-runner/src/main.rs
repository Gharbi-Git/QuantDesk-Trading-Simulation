#[cfg(target_os = "linux")]
mod linux_worker {
    use quantdesk_strategy_runner::{
        runtime::docker_transport::DockerTransport,
        worker::{
            bridge::Bridge,
            journal::Journal,
            maintenance::Maintenance,
            native::{EnvironmentConfig, NativeRuntime, read_bounded},
            service::{Settings, Worker},
        },
    };
    use serde::Deserialize;
    use std::{
        path::PathBuf,
        rc::Rc,
        sync::atomic::{AtomicBool, Ordering},
        time::Duration,
    };
    #[derive(Deserialize)]
    #[serde(rename_all = "camelCase", deny_unknown_fields)]
    struct Config {
        settings: Settings,
        engine_id: String,
        provisioner_image_id: String,
        owner_uid: u32,
        docker_executable: PathBuf,
        docker_config_directory: PathBuf,
        journal_directory: PathBuf,
        environments: Vec<EnvironmentConfig>,
        bridge_executable: PathBuf,
        bridge_arguments: Vec<String>,
        bridge_timeout_ms: u64,
        #[serde(default)]
        dependency_maintenance: Option<Maintenance>,
    }
    pub async fn run() -> Result<(), String> {
        let args = std::env::args_os().skip(1).collect::<Vec<_>>();
        if args.len() != 2 || args[0] != "--config" {
            return Err(
                "usage: quantdesk-strategy-runner --config /absolute/trusted/worker.json".into(),
            );
        }
        let path = PathBuf::from(&args[1]);
        if !path.is_absolute() {
            return Err("configuration path must be absolute".into());
        }
        let config: Config = serde_json::from_slice(&read_bounded(&path, 1024 * 1024)?)
            .map_err(|_| "invalid worker configuration")?;
        config.settings.validate()?;
        if config.settings.environment_coordination_digest.is_some()
            && config
                .dependency_maintenance
                .as_ref()
                .is_some_and(|m| !m.on_demand)
        {
            return Err("coordinated environment maintenance must be on demand".into());
        }
        let journal = Journal::open(&config.journal_directory, config.owner_uid)?;
        let transport = DockerTransport::new(
            config.docker_executable,
            config.docker_config_directory.clone(),
        )
        .map_err(|e| e.to_string())?;
        if let Some(maintenance) = config.dependency_maintenance.as_ref()
            && !maintenance.on_demand
            && journal.pending()?.is_empty()
            && journal.pending_claim()?.is_none()
        {
            // No active or pending attempts may reserve these environments.
            NativeRuntime::verify_idle_transport(
                &transport,
                std::time::Instant::now() + Duration::from_secs(30),
            )
            .await?;
            let registered = config
                .environments
                .iter()
                .map(|e| e.digest.clone())
                .collect::<Vec<_>>();
            maintenance
                .run(
                    &config.engine_id,
                    &config.docker_config_directory,
                    &registered,
                )
                .await?;
        }
        if let Some(m) = config.dependency_maintenance.as_ref() {
            m.validate_registry(&config.environments)?;
        }
        let dynamic = config
            .dependency_maintenance
            .as_ref()
            .is_some_and(|m| m.on_demand);
        let registered = config
            .environments
            .iter()
            .map(|e| e.digest.clone())
            .collect::<Vec<_>>();
        let engine = config.engine_id.clone();
        let runtime = NativeRuntime::new_with_lazy(
            transport,
            config.engine_id,
            config.provisioner_image_id,
            config.owner_uid,
            config.environments,
            dynamic,
        )?;
        let bridge = Bridge::new(
            config.bridge_executable,
            config.bridge_arguments,
            Duration::from_millis(config.bridge_timeout_ms),
        )?;
        let mut worker = Worker::new(config.settings, runtime, Rc::new(bridge), journal)?;
        if let Some(maintenance) = config.dependency_maintenance.filter(|m| m.on_demand) {
            worker = worker.with_maintenance(
                maintenance,
                engine,
                config.docker_config_directory,
                registered,
            );
        }
        let shutdown = Rc::new(AtomicBool::new(false));
        let flag = shutdown.clone();
        let mut term = tokio::signal::unix::signal(tokio::signal::unix::SignalKind::terminate())
            .map_err(|_| "SIGTERM handler unavailable")?;
        let mut interrupt =
            tokio::signal::unix::signal(tokio::signal::unix::SignalKind::interrupt())
                .map_err(|_| "SIGINT handler unavailable")?;
        let handler = tokio::task::spawn_local(async move {
            tokio::select! {_=term.recv()=>{},_=interrupt.recv()=>{}}
            flag.store(true, Ordering::Release);
        });
        let result = worker.run(shutdown).await;
        handler.abort();
        let _ = handler.await;
        result
    }
}
#[cfg(target_os = "linux")]
#[tokio::main]
async fn main() {
    let local = tokio::task::LocalSet::new();
    if let Err(e) = local.run_until(linux_worker::run()).await {
        eprintln!("worker failed closed: {e}");
        std::process::exit(1);
    }
}
#[cfg(not(target_os = "linux"))]
fn main() {
    eprintln!(
        "QuantDesk permanent worker requires a trusted native Linux execution host; use Windows for development and Docker acceptance."
    );
    std::process::exit(1);
}

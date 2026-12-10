//! Trusted quiescent dependency maintenance. No job can supply paths or
//! select an administrative operation. It runs under the exclusive host lock.
use serde::Deserialize;
use std::{
    path::{Path, PathBuf},
    process::Stdio,
    time::Duration,
};
use tokio::io::AsyncReadExt;

#[derive(Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Maintenance {
    pub python: PathBuf,
    pub script: PathBuf,
    pub configuration: PathBuf,
    #[serde(default)]
    pub on_demand: bool,
}
impl Maintenance {
    pub fn validate_registry(
        &self,
        configs: &[super::native::EnvironmentConfig],
    ) -> Result<(), String> {
        if !self.on_demand {
            return Ok(());
        }
        let v: serde_json::Value = serde_json::from_slice(&super::native::read_bounded(
            &self.configuration,
            256 * 1024,
        )?)
        .map_err(|_| "invalid maintenance registry")?;
        let state = PathBuf::from(
            v["stateDir"]
                .as_str()
                .ok_or("missing maintenance state directory")?,
        );
        if !state.is_absolute() {
            return Err("cache state must be absolute".into());
        }
        let entries = v["prepare"]
            .as_array()
            .ok_or("missing maintenance entries")?;
        for config in configs {
            if let (Some(lock), Some(receipt)) = (&config.lock_path, &config.receipt_path) {
                if !super::contracts::digest(&config.digest) {
                    return Err("invalid maintenance digest".into());
                }
                let expected = state.join(&config.digest[7..]).join("receipt.json");
                if receipt != &expected
                    || !entries.iter().any(|e| {
                        e["digest"] == config.digest
                            && e["imageId"] == config.image_id
                            && e["lock"]
                                .as_str()
                                .is_some_and(|p| Path::new(p) == lock.as_path())
                    })
                {
                    return Err(
                        "lazy environment must match approved plan and canonical receipt path"
                            .into(),
                    );
                }
            }
        }
        Ok(())
    }
    pub async fn run(
        &self,
        engine: &str,
        docker_config: &Path,
        registered: &[String],
    ) -> Result<(), String> {
        self.run_selected(engine, docker_config, registered, None)
            .await
    }
    pub async fn run_selected(
        &self,
        engine: &str,
        docker_config: &Path,
        registered: &[String],
        selected: Option<&str>,
    ) -> Result<(), String> {
        if selected.is_some_and(|d| !registered.iter().any(|r| r == d)) {
            return Err("unregistered maintenance selection".into());
        }
        if [&self.python, &self.script, &self.configuration]
            .iter()
            .any(|p| !p.is_absolute() || !p.is_file())
        {
            return Err("invalid trusted maintenance paths".into());
        }
        let mut command = tokio::process::Command::new(&self.python);
        command
            .arg("-B")
            .arg(&self.script)
            .arg(&self.configuration)
            .arg(engine)
            .args(registered);
        if let Some(d) = selected {
            command.arg("--only").arg(d);
        }
        let mut child = command
            .env_clear()
            .env("PATH", "/usr/bin:/bin")
            .env("DOCKER_CONFIG", docker_config)
            .stdin(Stdio::null())
            .stdout(Stdio::piped())
            .stderr(Stdio::inherit())
            .kill_on_drop(true)
            .spawn()
            .map_err(|_| "cache maintenance startup failed")?;
        let stdout = child.stdout.take().ok_or("maintenance stdout")?;
        let operation = async {
            let mut data = Vec::new();
            stdout
                .take(4097)
                .read_to_end(&mut data)
                .await
                .map_err(|_| "maintenance read failed")?;
            if data.len() > 4096 {
                return Err("maintenance output exceeds bound");
            }
            if !child
                .wait()
                .await
                .map_err(|_| "maintenance wait failed")?
                .success()
                || data != b"M05_W_STARTUP_CACHE_MAINTENANCE_OK\n"
            {
                return Err("cache maintenance failed; retain resources");
            }
            Ok(())
        };
        tokio::time::timeout(Duration::from_secs(900), operation)
            .await
            .map_err(|_| "cache maintenance deadline elapsed; reconcile helpers and cache lock")?
            .map_err(str::to_owned)
    }
}

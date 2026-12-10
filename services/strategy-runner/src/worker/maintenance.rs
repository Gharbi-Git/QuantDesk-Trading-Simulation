//! Trusted startup-only dependency maintenance. No job can supply paths or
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
}
impl Maintenance {
    pub async fn run(
        &self,
        engine: &str,
        docker_config: &Path,
        registered: &[String],
    ) -> Result<(), String> {
        if [&self.python, &self.script, &self.configuration]
            .iter()
            .any(|p| !p.is_absolute() || !p.is_file())
        {
            return Err("invalid trusted maintenance paths".into());
        }
        let mut child = tokio::process::Command::new(&self.python)
            .arg("-B")
            .arg(&self.script)
            .arg(&self.configuration)
            .arg(engine)
            .args(registered)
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

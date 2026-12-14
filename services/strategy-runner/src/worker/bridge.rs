//! Bounded trusted coordinator bridge. No researcher-controlled executable,
//! arguments, endpoint or credentials. Each RPC has an independent deadline.
use super::contracts::MAX_MESSAGE;
use serde_json::Value;
use std::{future::Future, path::PathBuf, pin::Pin, process::Stdio, time::Duration};
use tokio::io::{AsyncReadExt, AsyncWriteExt};

pub trait Coordinator {
    fn call(&self, request: Value) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>>;
}
#[derive(Debug)]
pub struct Bridge {
    executable: PathBuf,
    arguments: Vec<String>,
    timeout: Duration,
}
// Fixed categories from the trusted HTTPS bridge; never expose stderr/body.
fn bridge_exit_reason(code: Option<i32>) -> &'static str {
    match code {
        Some(40) => "bridge_http_400",
        Some(41) => "bridge_http_401",
        Some(43) => "bridge_http_403",
        Some(49) => "bridge_http_409",
        Some(44) => "bridge_http_429",
        Some(53) => "bridge_http_503",
        Some(50) => "bridge_http_other",
        Some(60) => "bridge_socket_timeout",
        Some(61) => "bridge_tls_error",
        Some(62) => "bridge_io_error",
        Some(63) => "bridge_invalid_data",
        None => "bridge_terminated",
        _ => "coordinator bridge failed",
    }
}
impl Bridge {
    pub fn new(
        executable: PathBuf,
        arguments: Vec<String>,
        timeout: Duration,
    ) -> Result<Self, String> {
        if !executable.is_absolute()
            || !executable.is_file()
            || arguments.len() > 8
            || arguments.iter().any(|a| a.len() > 4096)
            || timeout.is_zero()
            || timeout > Duration::from_secs(10)
        {
            return Err("invalid trusted bridge configuration".into());
        }
        Ok(Self {
            executable,
            arguments,
            timeout,
        })
    }
    async fn exchange(&self, request: Value) -> Result<Value, String> {
        let bytes = tokio::task::spawn_blocking(move || serde_json::to_vec(&request))
            .await
            .map_err(|_| "bridge encoder task failed")?
            .map_err(|_| "bridge request encoding")?;
        if bytes.len() > MAX_MESSAGE {
            return Err("bridge request too large".into());
        }
        let mut child = tokio::process::Command::new(&self.executable)
            .args(&self.arguments)
            .env_clear()
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::null())
            .kill_on_drop(true)
            .spawn()
            .map_err(|_| "bridge startup failed")?;
        let mut stdin = child.stdin.take().ok_or("bridge stdin")?;
        let stdout = child.stdout.take().ok_or("bridge stdout")?;
        let operation = async {
            let write = async move {
                stdin
                    .write_all(&bytes)
                    .await
                    .map_err(|_| "bridge write failed")?;
                stdin
                    .shutdown()
                    .await
                    .map_err(|_| "bridge input close failed")?;
                drop(stdin);
                Ok::<(), &str>(())
            };
            let read = async move {
                let mut result = Vec::new();
                stdout
                    .take(MAX_MESSAGE as u64 + 1)
                    .read_to_end(&mut result)
                    .await
                    .map_err(|_| "bridge read failed")?;
                if result.len() > MAX_MESSAGE {
                    return Err("bridge response too large");
                }
                Ok(result)
            };
            let (_, result) = tokio::try_join!(write, read)?;
            let status = child.wait().await.map_err(|_| "bridge wait failed")?;
            if !status.success() {
                return Err(bridge_exit_reason(status.code()));
            }
            tokio::task::spawn_blocking(move || serde_json::from_slice::<Value>(&result))
                .await
                .map_err(|_| "bridge decoder task failed")?
                .map_err(|_| "invalid coordinator response")
        };
        tokio::time::timeout(self.timeout, operation)
            .await
            .map_err(|_| "coordinator RPC timed out")?
            .map_err(str::to_owned)
    }
}
impl Coordinator for Bridge {
    fn call(&self, request: Value) -> Pin<Box<dyn Future<Output = Result<Value, String>> + '_>> {
        Box::pin(self.exchange(request))
    }
}

#[cfg(test)]
mod diagnostic_tests {
    use super::bridge_exit_reason;

    #[test]
    fn bridge_exit_categories_are_fixed() {
        assert_eq!(bridge_exit_reason(Some(49)), "bridge_http_409");
        assert_eq!(bridge_exit_reason(Some(60)), "bridge_socket_timeout");
        assert_eq!(bridge_exit_reason(Some(61)), "bridge_tls_error");
        assert_eq!(bridge_exit_reason(None), "bridge_terminated");
        assert_eq!(bridge_exit_reason(Some(99)), "coordinator bridge failed");
    }
}

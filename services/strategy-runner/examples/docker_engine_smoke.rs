//! M05 controlled Docker Engine compatibility check.
//!
//! Uses trusted local infrastructure configuration.
//! No container creation or researcher execution.

use std::error::Error;
use std::io;
use std::path::PathBuf;
use std::time::{Duration, Instant};

use quantdesk_strategy_runner::runtime::docker_engine::verify_engine;

use quantdesk_strategy_runner::runtime::docker_transport::DockerTransport;

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), Box<dyn Error>> {
    let mut arguments = std::env::args_os().skip(1);

    let (Some(executable), Some(configuration), Some(expected_engine_id), None) = (
        arguments.next(),
        arguments.next(),
        arguments.next(),
        arguments.next(),
    ) else {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "Usage: docker_engine_smoke \
             <docker-executable> \
             <empty-config-directory> \
             <expected-engine-id>",
        )
        .into());
    };

    let expected_engine_id = expected_engine_id.into_string().map_err(|_| {
        io::Error::new(
            io::ErrorKind::InvalidInput,
            "Invalid engine identity encoding.",
        )
    })?;

    let transport = DockerTransport::new(PathBuf::from(executable), PathBuf::from(configuration))?;

    println!("PASS trusted Docker transport configuration");

    let engine = verify_engine(
        &transport,
        &expected_engine_id,
        Instant::now() + Duration::from_secs(30),
    )
    .await?;

    println!("PASS configured Docker Engine identity");
    println!("PASS Linux Docker Engine");

    println!("Server version: {}", engine.server_version());

    println!(
        "Negotiated API version: {}",
        engine.negotiated_api_version()
    );

    println!("Architecture: {}", engine.architecture().as_str());

    println!("PASS cgroup v2 with {} driver", engine.cgroup_driver());

    println!("PASS advertised CPU quota support");
    println!("PASS advertised memory limit support");
    println!("PASS advertised swap limit support");
    println!("PASS advertised PID limit support");
    println!("PASS built-in seccomp configuration");
    println!("PASS advertised cgroup namespace support");
    println!("PASS registered default runc runtime");

    println!("M05_DOCKER_ENGINE_VERIFICATION_OK");

    Ok(())
}

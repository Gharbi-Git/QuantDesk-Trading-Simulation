//! M05 controlled Docker transport demonstration.
//!
//! Executes read-only Docker version and info queries.
//! Does not create, start or remove containers.

use std::error::Error;
use std::io;
use std::path::PathBuf;
use std::time::{Duration, Instant};

use quantdesk_strategy_runner::runtime::docker_transport::{DockerQuery, DockerTransport};

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), Box<dyn Error>> {
    let mut arguments = std::env::args_os().skip(1);

    let (Some(executable), Some(configuration), None) =
        (arguments.next(), arguments.next(), arguments.next())
    else {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "Usage: docker_transport_smoke \
                 <docker-executable> \
                 <empty-config-directory>",
        )
        .into());
    };

    let transport = DockerTransport::new(PathBuf::from(executable), PathBuf::from(configuration))?;

    println!("PASS trusted Docker transport configuration");

    println!("Local endpoint: {}", transport.endpoint());

    for query in [DockerQuery::Version, DockerQuery::Info] {
        let output = transport
            .query(query, Instant::now() + Duration::from_secs(15))
            .await?;

        // Smoke-test JSON syntax only.
        // Strict response schema and daemon capability
        // verification belong to the next checkpoint.
        let document: serde_json::Value = serde_json::from_slice(output.stdout())?;

        if !document.is_object() {
            return Err(io::Error::other("Expected Docker JSON object.").into());
        }

        println!(
            "PASS Docker {query:?} response: \
             {} stdout bytes, {} stderr bytes",
            output.stdout().len(),
            output.stderr().len()
        );
    }

    println!("M05_DOCKER_TRANSPORT_SMOKE_OK");

    Ok(())
}

//! M05 controlled immutable image verification.
//!
//! All arguments are supplied by trusted development
//! infrastructure. No researcher job is accepted.
//!
//! The logical environment digest below is a
//! development placeholder, not a catalog approval.

use std::error::Error;
use std::ffi::OsStr;
use std::io;
use std::path::PathBuf;
use std::time::{Duration, Instant};

use quantdesk_strategy_runner::runtime::docker_image::verify_image;

use quantdesk_strategy_runner::runtime::docker_transport::DockerTransport;

use quantdesk_strategy_runner::runtime::sandbox_specification::{
    ApprovedEnvironment, ENVIRONMENT_ID, ENVIRONMENT_PROFILE_ID, ENVIRONMENT_VERSION,
    EnvironmentIdentity,
};

fn utf8(value: &OsStr) -> io::Result<&str> {
    value.to_str().ok_or_else(|| {
        io::Error::new(
            io::ErrorKind::InvalidInput,
            "Invalid trusted argument encoding.",
        )
    })
}

#[tokio::main(flavor = "current_thread")]
async fn main() -> Result<(), Box<dyn Error>> {
    let arguments: Vec<_> = std::env::args_os().skip(1).collect();

    let [
        executable,
        configuration,
        engine_id,
        image_id,
        base_reference,
        python_version,
    ] = arguments.as_slice()
    else {
        return Err(io::Error::new(
            io::ErrorKind::InvalidInput,
            "Usage: docker_image_smoke \
             <docker-executable> \
             <empty-config-directory> \
             <expected-engine-id> \
             <approved-image-id> \
             <expected-base-reference> \
             <expected-python-version>",
        )
        .into());
    };

    let transport = DockerTransport::new(
        PathBuf::from(executable.as_os_str()),
        PathBuf::from(configuration.as_os_str()),
    )?;

    let approved = ApprovedEnvironment::new(
        EnvironmentIdentity {
            profile_id: ENVIRONMENT_PROFILE_ID.to_owned(),

            environment_id: ENVIRONMENT_ID.to_owned(),

            version: ENVIRONMENT_VERSION.to_owned(),

            // Development placeholder only.
            // Phase 7 will supply the actual
            // immutable catalog environment digest.
            digest: format!("sha256:{}", "a".repeat(64)),

            python_version: utf8(python_version)?.to_owned(),
        },
        utf8(image_id)?,
    )?;

    println!("PASS trusted development environment configuration");

    let image = verify_image(
        &transport,
        utf8(engine_id)?,
        &approved,
        utf8(base_reference)?,
        Instant::now() + Duration::from_secs(30),
    )
    .await?;

    println!("PASS Docker Engine compatibility");

    println!("PASS immutable image identity: {}", image.image_id());

    println!(
        "PASS Linux image architecture: {}",
        image.architecture().as_str()
    );

    println!("PASS pinned base reference: {}", image.base_reference());

    println!(
        "PASS approved Python version metadata: {}",
        image.python_version()
    );

    println!("PASS filesystem layer identities: {}", image.layer_count());

    println!("PASS QuantDesk environment labels");
    println!("PASS non-root image identity");
    println!("PASS fixed Python entry point");
    println!("PASS fixed working directory");
    println!("PASS exact image environment policy");
    println!("PASS no unapproved image defaults");

    println!("M05_DOCKER_IMAGE_VERIFICATION_OK");

    Ok(())
}

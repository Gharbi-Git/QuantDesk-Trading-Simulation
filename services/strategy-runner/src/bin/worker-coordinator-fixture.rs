//! Acceptance-only local coordinator process. Never deploy as an authority.
#[cfg(target_os = "linux")]
fn fixture() -> Result<(), Box<dyn std::error::Error>> {
    use serde_json::{Value, json};
    use std::{
        fs::{self, OpenOptions},
        io::{Read, Write},
        os::unix::fs::OpenOptionsExt,
        path::PathBuf,
    };
    let args = std::env::args_os().skip(1).collect::<Vec<_>>();
    if args.len() != 2 || args[0] != "--acceptance-only" {
        return Err("fixture CLI disabled".into());
    }
    let root = PathBuf::from(&args[1]);
    if !root.is_absolute()
        || !root
            .file_name()
            .and_then(|v| v.to_str())
            .is_some_and(|v| v.starts_with("quantdesk-w-daemon-"))
    {
        return Err("invalid fixture directory".into());
    }
    let lock = OpenOptions::new()
        .read(true)
        .write(true)
        .create(true)
        .truncate(false)
        .mode(0o600)
        .open(root.join("lock"))?;
    lock.lock()?;
    let mut input = Vec::new();
    std::io::stdin()
        .take(24 * 1024 * 1024 + 1)
        .read_to_end(&mut input)?;
    if input.len() > 24 * 1024 * 1024 {
        return Err("fixture message too large".into());
    }
    let request: Value = serde_json::from_slice(&input)?;
    let state_path = root.join("state.json");
    let mut state: Value = serde_json::from_slice(&fs::read(&state_path)?)?;
    let id = &request["requestId"];
    let payload = &request["payload"];
    let job = state["job"].clone();
    let key_value = job["key"].clone();
    let key = &key_value;
    let response = match request["operation"].as_str().ok_or("operation")? {
        "health" if payload["workerId"] == key["workerId"] => {
            json!({"requestId":id,"workerId":key["workerId"],"ready":true})
        }
        "claim" if payload["workerId"] == key["workerId"] => {
            let old = state["claimId"].clone();
            if old.is_null() {
                state["claimId"] = id.clone();
                json!({"requestId":id,"job":job})
            } else if &old == id && state["allowRecovery"] != true {
                json!({"requestId":id,"job":job})
            } else {
                json!({"requestId":id,"job":null})
            }
        }
        "resolveClaim"
            if payload["workerId"] == key["workerId"] && state["allowRecovery"] == true =>
        {
            json!({"requestId":id,"workerId":key["workerId"],"claimId":payload["claimId"],"resolved":true})
        }
        "renew" if payload == key && state["allowRecovery"] != true => {
            json!({"requestId":id,"key":key,"remainingMs":120000,"ownershipRemainingMs":120000,"directive":"RUN_ALLOWED"})
        }
        "progress" if &payload["key"] == key => json!({"requestId":id,"key":key,"accepted":true}),
        "recoverGrant" if &payload["key"] == key && state["allowRecovery"] == true => {
            json!({"requestId":id,"job":job,"remainingMs":120000,"exclusiveAbandonment":true})
        }
        "recovered" if &payload["record"]["key"] == key && state["allowRecovery"] == true => {
            if !state["recovered"].is_null() && state["recovered"] != *payload {
                return Err("conflicting recovery".into());
            }
            state["recovered"] = payload.clone();
            json!({"requestId":id,"key":key,"accepted":true})
        }
        _ => return Err("unexpected fixture operation".into()),
    };
    let tmp = root.join("state.tmp");
    let mut f = OpenOptions::new()
        .write(true)
        .create(true)
        .truncate(true)
        .mode(0o600)
        .open(&tmp)?;
    f.write_all(&serde_json::to_vec(&state)?)?;
    f.sync_all()?;
    fs::rename(tmp, state_path)?;
    std::io::stdout().write_all(&serde_json::to_vec(&response)?)?;
    Ok(())
}
#[cfg(target_os = "linux")]
fn main() {
    if let Err(e) = fixture() {
        eprintln!("acceptance coordinator rejected request: {e}");
        std::process::exit(1);
    }
}
#[cfg(not(target_os = "linux"))]
fn main() {
    std::process::exit(1);
}

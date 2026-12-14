//! Local, trusted Phase D environment binding. The lock and receipt are supplied
//! by the administrator/worker, never by an untrusted execution request.
//! A receipt binds bytes; it does not independently grant user entitlement.
use super::sandbox_specification::is_canonical_sha256;
use serde::Deserialize;
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;

pub const DEPENDENCY_PATH: &str = "/environment";
pub const DEPENDENCY_POLICY: &str = "wheel-only-v1";
pub const MAX_LOCK_BYTES: usize = 256 * 1024;
const MAX_PACKAGES: usize = 64;

#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct LockedWheel {
    pub name: String,
    pub version: String,
    pub filename: String,
    pub sha256: String,
}
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
pub struct DependencyLock {
    pub policy: String,
    pub image_id: String,
    pub python_version: String,
    pub architecture: String,
    pub wheels: Vec<LockedWheel>,
}
#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(deny_unknown_fields, rename_all = "camelCase")]
struct Receipt {
    engine_id: String,
    lock_digest: String,
    manifest_digest: String,
    volume: String,
}
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum DependencyError {
    InvalidLock,
    InvalidReceipt,
    InvalidVolume,
}
impl fmt::Display for DependencyError {
    fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(f, "Dependency binding rejected: {self:?}")
    }
}
impl Error for DependencyError {}

fn digest(bytes: &[u8]) -> String {
    format!("sha256:{:x}", Sha256::digest(bytes))
}
fn safe_ascii(s: &str, max: usize) -> bool {
    !s.is_empty()
        && s.len() <= max
        && s.bytes()
            .all(|b| b.is_ascii_alphanumeric() || matches!(b, b'.' | b'_' | b'-' | b'+' | b'!'))
}
fn canonical_name(s: &str) -> bool {
    !s.is_empty()
        && s.len() <= 128
        && s.as_bytes()[0].is_ascii_alphanumeric()
        && s.as_bytes()[s.len() - 1].is_ascii_alphanumeric()
        && s.bytes()
            .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
        && !s.contains("--")
}
fn python_patch(s: &str) -> bool {
    s.strip_prefix("3.12.")
        .is_some_and(|p| p.parse::<u32>().is_ok_and(|n| n.to_string() == p))
}
impl DependencyLock {
    pub fn parse(bytes: &[u8]) -> Result<Self, DependencyError> {
        if bytes.is_empty() || bytes.len() > MAX_LOCK_BYTES {
            return Err(DependencyError::InvalidLock);
        }
        // Deserialize the original bytes to reject duplicate known fields.
        let lock: Self = serde_json::from_slice(bytes).map_err(|_| DependencyError::InvalidLock)?;
        let shape: serde_json::Value =
            serde_json::from_slice(bytes).map_err(|_| DependencyError::InvalidLock)?;
        if serde_json::to_vec(&shape).map_err(|_| DependencyError::InvalidLock)? != bytes
            || lock.policy != DEPENDENCY_POLICY
            || !is_canonical_sha256(&lock.image_id)
            || !python_patch(&lock.python_version)
            || !matches!(lock.architecture.as_str(), "amd64" | "arm64")
            || lock.wheels.is_empty()
            || lock.wheels.len() > MAX_PACKAGES
        {
            return Err(DependencyError::InvalidLock);
        }
        let mut previous = "";
        for wheel in &lock.wheels {
            if !canonical_name(&wheel.name)
                || wheel.name.as_str() <= previous
                || !safe_ascii(&wheel.version, 128)
                || !safe_ascii(&wheel.filename, 240)
                || !wheel.filename.ends_with(".whl")
                || !is_canonical_sha256(&wheel.sha256)
            {
                return Err(DependencyError::InvalidLock);
            }
            previous = &wheel.name;
        }
        Ok(lock)
    }
}
/// A validated local receipt. Only a trusted caller can approve the lock and
/// manifest digest. The native gate independently verifies the mounted tree.
#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DependencyBinding {
    lock: DependencyLock,
    receipt: Receipt,
}
impl DependencyBinding {
    pub fn from_trusted_receipt(
        lock_bytes: &[u8],
        receipt_bytes: &[u8],
    ) -> Result<Self, DependencyError> {
        let lock = DependencyLock::parse(lock_bytes)?;
        if receipt_bytes.is_empty() || receipt_bytes.len() > 4096 {
            return Err(DependencyError::InvalidReceipt);
        }
        let receipt: Receipt =
            serde_json::from_slice(receipt_bytes).map_err(|_| DependencyError::InvalidReceipt)?;
        let lock_digest = digest(lock_bytes);
        if receipt.lock_digest != lock_digest
            || !is_canonical_sha256(&receipt.manifest_digest)
            || receipt.volume != format!("quantdesk-m05-env-{}", &lock_digest[7..])
            || !safe_ascii(&receipt.engine_id, 128)
        {
            return Err(DependencyError::InvalidReceipt);
        }
        Ok(Self { lock, receipt })
    }
    pub fn digest(&self) -> &str {
        &self.receipt.lock_digest
    }
    pub fn manifest_digest(&self) -> &str {
        &self.receipt.manifest_digest
    }
    pub fn engine_id(&self) -> &str {
        &self.receipt.engine_id
    }
    pub fn image_id(&self) -> &str {
        &self.lock.image_id
    }
    pub fn python_version(&self) -> &str {
        &self.lock.python_version
    }
    pub fn architecture(&self) -> &str {
        &self.lock.architecture
    }
    pub fn volume(&self) -> &str {
        &self.receipt.volume
    }
    pub fn labels(&self) -> BTreeMap<String, String> {
        [
            ("io.quantdesk.purpose", "m05-dependency-environment"),
            ("io.quantdesk.engine", self.engine_id()),
            ("io.quantdesk.environment.digest", self.digest()),
            ("io.quantdesk.runtime.image", self.image_id()),
        ]
        .into_iter()
        .map(|(k, v)| (k.to_owned(), v.to_owned()))
        .collect()
    }
    pub fn mount_argument(&self) -> String {
        format!(
            "type=volume,source={},target={DEPENDENCY_PATH},readonly,volume-nocopy",
            self.volume()
        )
    }
    pub fn verify_volume_document(&self, bytes: &[u8]) -> Result<(), DependencyError> {
        #[derive(Deserialize)]
        #[serde(rename_all = "PascalCase")]
        struct Volume {
            name: String,
            driver: String,
            scope: String,
            labels: BTreeMap<String, String>,
            options: Option<BTreeMap<String, String>>,
        }
        if bytes.is_empty() || bytes.len() > 32 * 1024 {
            return Err(DependencyError::InvalidVolume);
        }
        let document = super::docker_inspection::parse_document(bytes)
            .map_err(|_| DependencyError::InvalidVolume)?;
        let v: Volume =
            serde_json::from_value(document).map_err(|_| DependencyError::InvalidVolume)?;
        if v.name != self.volume()
            || v.driver != "local"
            || v.scope != "local"
            || v.labels != self.labels()
            || v.options.is_some_and(|o| !o.is_empty())
        {
            return Err(DependencyError::InvalidVolume);
        }
        Ok(())
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    fn lock() -> Vec<u8> {
        serde_json::to_vec(&json!({"policy":DEPENDENCY_POLICY,"imageId":format!("sha256:{}","a".repeat(64)),"pythonVersion":"3.12.9","architecture":"amd64","wheels":[{"name":"numpy","version":"2.1.0","filename":"numpy-2.1.0-cp312-cp312-manylinux_x86_64.whl","sha256":format!("sha256:{}","b".repeat(64))}]})).unwrap()
    }
    fn receipt(bytes: &[u8]) -> Vec<u8> {
        let id = digest(bytes);
        serde_json::to_vec(&json!({"engineId":"trusted-engine","lockDigest":id,"manifestDigest":format!("sha256:{}","c".repeat(64)),"volume":format!("quantdesk-m05-env-{}",&id[7..])})).unwrap()
    }
    #[test]
    fn binds_exact_canonical_lock_and_receipt() {
        let bytes = lock();
        let binding = DependencyBinding::from_trusted_receipt(&bytes, &receipt(&bytes)).unwrap();
        assert_eq!(binding.digest(), digest(&bytes));
        assert!(
            binding
                .mount_argument()
                .ends_with(",readonly,volume-nocopy")
        );
        let volume = json!({"Name":binding.volume(),"Driver":"local","Scope":"local","Labels":binding.labels(),"Options":null});
        binding
            .verify_volume_document(&serde_json::to_vec(&volume).unwrap())
            .unwrap();
        let mut bad = volume;
        bad["Options"] = json!({"device":"/"});
        assert_eq!(
            binding.verify_volume_document(&serde_json::to_vec(&bad).unwrap()),
            Err(DependencyError::InvalidVolume)
        );
    }
    #[test]
    fn dependency_gate_binds_both_digests_without_changing_core_gate() {
        use crate::runtime::script_gate::ScriptGateCommand;
        let bytes = lock();
        let binding = DependencyBinding::from_trusted_receipt(&bytes, &receipt(&bytes)).unwrap();
        let core = ScriptGateCommand::from_relative_entry_point("main.py").unwrap();
        let gated = ScriptGateCommand::from_relative_entry_point_with_dependencies(
            "main.py",
            Some(&binding),
        )
        .unwrap();
        assert_eq!(gated.arguments().len(), core.arguments().len() + 2);
        assert_eq!(gated.arguments()[9], binding.digest());
        assert_eq!(gated.arguments()[10], binding.manifest_digest());
        let mut command = Vec::new();
        for arg in gated.argv() {
            command.extend_from_slice(arg.as_bytes());
            command.push(0);
        }
        gated.verify_command_line(&command).unwrap();
        assert!(core.verify_command_line(&command).is_err());
        let last = command.len() - 2;
        command[last] = if command[last] == b'a' { b'b' } else { b'a' };
        assert!(gated.verify_command_line(&command).is_err());
    }
    #[test]
    fn rejects_noncanonical_or_substituted_lock() {
        let bytes = lock();
        let rec = receipt(&bytes);
        let mut value: serde_json::Value = serde_json::from_slice(&bytes).unwrap();
        value["wheels"][0]["version"] = json!("2.2.0");
        assert!(
            DependencyBinding::from_trusted_receipt(&serde_json::to_vec(&value).unwrap(), &rec)
                .is_err()
        );
        let mut spaced = bytes;
        spaced.push(b'\n');
        assert!(DependencyLock::parse(&spaced).is_err());
        value["wheels"][0]["filename"] = json!("../bad.whl");
        assert!(DependencyLock::parse(&serde_json::to_vec(&value).unwrap()).is_err());
    }
}

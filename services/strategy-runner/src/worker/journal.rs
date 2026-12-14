//! Local non-authoritative launch markers. The durable job and result are
//! owned by the coordinator. Markers survive worker loss and prevent replay.
use super::contracts::{Evidence, Key, MAX_MESSAGE, Record};
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::{
    fs::{self, File, OpenOptions},
    io::Write,
    os::unix::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
};

const MAX_RECORDS: usize = 100_000;
#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct Delivery {
    pub request_id: String,
    pub operation: String,
    pub evidence: Evidence,
}
pub struct Journal {
    directory: PathBuf,
    _lock: File,
}
fn io_error(e: std::io::Error) -> String {
    e.to_string()
}
fn stem(key: &Key) -> Result<String, String> {
    Ok(format!(
        "{:x}",
        Sha256::digest(serde_json::to_vec(key).map_err(|_| "journal identity encoding")?)
    ))
}
impl Journal {
    pub fn open(directory: &Path, uid: u32) -> Result<Self, String> {
        let m = fs::symlink_metadata(directory).map_err(io_error)?;
        if !directory.is_absolute() || !m.is_dir() || m.uid() != uid || m.mode() & 0o077 != 0 {
            return Err("journal must be an existing private trusted directory".into());
        }
        let path = directory.join("worker.lock");
        if let Ok(m) = fs::symlink_metadata(&path)
            && (!m.is_file() || m.uid() != uid || m.nlink() != 1 || m.mode() & 0o077 != 0)
        {
            return Err("unsafe worker lock".into());
        }
        let lock = OpenOptions::new()
            .read(true)
            .write(true)
            .create(true)
            .truncate(false)
            .mode(0o600)
            .open(path)
            .map_err(io_error)?;
        lock.try_lock()
            .map_err(|_| "exclusive worker host lock unavailable")?;
        Ok(Self {
            directory: directory.to_owned(),
            _lock: lock,
        })
    }
    fn path(&self, key: &Key, suffix: &str) -> Result<PathBuf, String> {
        Ok(self.directory.join(format!("{}.{suffix}", stem(key)?)))
    }
    fn sync(&self) -> Result<(), String> {
        File::open(&self.directory)
            .and_then(|f| f.sync_all())
            .map_err(io_error)
    }
    pub fn seen(&self, key: &Key) -> Result<bool, String> {
        Ok(self.path(key, "pending")?.try_exists().map_err(io_error)?
            || self.path(key, "done")?.try_exists().map_err(io_error)?)
    }
    pub fn begin(&self, record: &Record) -> Result<(), String> {
        if self.seen(&record.key)? {
            return Err("duplicate attempt journal identity".into());
        }
        // Durable intent BEFORE any native allocation; a partial marker blocks recovery.
        if fs::read_dir(&self.directory)
            .map_err(io_error)?
            .take(MAX_RECORDS + 1)
            .count()
            >= MAX_RECORDS - 3
        {
            return Err("journal retention limit reached".into());
        }
        let mut file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .mode(0o600)
            .open(self.path(&record.key, "pending")?)
            .map_err(io_error)?;
        file.write_all(&serde_json::to_vec(record).map_err(|_| "journal encoding")?)
            .and_then(|()| file.sync_all())
            .map_err(io_error)?;
        self.sync()
    }
    // Empty immutable markers are bound by the existing SHA-256 key stem.
    // Their presence records a local observation, never process start or cleanup.
    fn marker_exists(&self, key: &Key, suffix: &str) -> Result<bool, String> {
        let path = self.path(key, suffix)?;
        match fs::symlink_metadata(&path) {
            Ok(m) => {
                let uid = fs::metadata(&self.directory).map_err(io_error)?.uid();
                if !m.is_file()
                    || m.uid() != uid
                    || m.nlink() != 1
                    || m.mode() & 0o077 != 0
                    || m.len() != 0
                {
                    return Err("invalid launch marker; preserve".into());
                }
                Ok(true)
            }
            Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(false),
            Err(e) => Err(io_error(e)),
        }
    }

    fn append_launch_marker(&self, record: &Record, suffix: &str) -> Result<(), String> {
        let pending: Record = serde_json::from_slice(&super::native::read_bounded(
            &self.path(&record.key, "pending")?,
            16 * 1024,
        )?)
        .map_err(|_| "invalid pending record")?;
        if pending != *record
            || self
                .path(&record.key, "done")?
                .try_exists()
                .map_err(io_error)?
        {
            return Err("launch marker binding invalid".into());
        }
        let intent = self.marker_exists(&record.key, "launch-intent")?;
        let ack = self.marker_exists(&record.key, "launch-ack")?;
        if ack || (suffix == "launch-intent" && intent) || (suffix == "launch-ack" && !intent) {
            return Err("invalid or duplicate launch marker transition".into());
        }
        let file = OpenOptions::new()
            .write(true)
            .create_new(true)
            .mode(0o600)
            .open(self.path(&record.key, suffix)?)
            .map_err(io_error)?;
        file.sync_all().map_err(io_error)?;
        self.sync()
    }

    pub(crate) fn record_launch_intent(&self, record: &Record) -> Result<(), String> {
        self.append_launch_marker(record, "launch-intent")
    }

    pub(crate) fn record_launch_ack(&self, record: &Record) -> Result<(), String> {
        self.append_launch_marker(record, "launch-ack")
    }

    pub(crate) fn launch_stage(&self, key: &Key) -> Result<&'static str, String> {
        match (
            self.marker_exists(key, "launch-intent")?,
            self.marker_exists(key, "launch-ack")?,
        ) {
            (true, true) => Ok("acknowledged"),
            (true, false) => Ok("intent_only"),
            (false, false) => Ok("unknown"),
            (false, true) => Err("launch acknowledgement without intent".into()),
        }
    }

    pub fn complete(&self, key: &Key) -> Result<(), String> {
        let done = self.path(key, "done")?;
        if done.try_exists().map_err(io_error)? {
            return Err("duplicate completion marker".into());
        }
        fs::rename(self.path(key, "pending")?, done).map_err(io_error)?;
        self.sync()?;
        self.clear_delivery(key)
    }
    pub fn begin_claim(&self, request: &serde_json::Value) -> Result<(), String> {
        let bytes = serde_json::to_vec(request).map_err(|_| "claim encoding")?;
        if bytes.len() > 4096 {
            return Err("claim intent too large".into());
        }
        let path = self.directory.join("claim-inflight");
        let mut f = OpenOptions::new()
            .write(true)
            .create_new(true)
            .mode(0o600)
            .open(path)
            .map_err(io_error)?;
        f.write_all(&bytes)
            .and_then(|()| f.sync_all())
            .map_err(io_error)?;
        self.sync()
    }
    pub fn pending_claim(&self) -> Result<Option<serde_json::Value>, String> {
        let path = self.directory.join("claim-inflight");
        if !path.try_exists().map_err(io_error)? {
            return Ok(None);
        }
        serde_json::from_slice(&super::native::read_bounded(&path, 4096)?)
            .map(Some)
            .map_err(|_| "invalid claim intent; preserve".into())
    }
    pub fn clear_claim(&self) -> Result<(), String> {
        fs::remove_file(self.directory.join("claim-inflight")).map_err(io_error)?;
        self.sync()
    }
    pub fn stage_delivery(&self, delivery: &Delivery) -> Result<(), String> {
        self.stage_delivery_inner(delivery, false)
    }
    // Only the recovery supervisor calls this after a fresh grant and verified
    // cleanup. Preserve the old delivery until its replacement is fsynced.
    pub fn stage_recovery_delivery(&self, delivery: &Delivery) -> Result<(), String> {
        if delivery.operation != "recovered" {
            return Err("not a recovery delivery".into());
        }
        self.stage_delivery_inner(delivery, true)
    }
    fn stage_delivery_inner(&self, delivery: &Delivery, recovery: bool) -> Result<(), String> {
        let key = &delivery.evidence.record.key;
        let pending = self.path(key, "pending")?;
        let record: Record =
            serde_json::from_slice(&super::native::read_bounded(&pending, 16 * 1024)?)
                .map_err(|_| "invalid pending record")?;
        if record != delivery.evidence.record
            || !matches!(
                delivery.operation.as_str(),
                "result" | "reconciliationRequired" | "recovered"
            )
            || delivery.request_id.is_empty()
            || delivery.request_id.len() > 128
        {
            return Err("delivery binding invalid".into());
        }
        let bytes = serde_json::to_vec(delivery).map_err(|_| "delivery encoding")?;
        if bytes.len() > MAX_MESSAGE {
            return Err("delivery exceeds bound".into());
        }
        let path = self.path(key, "delivery")?;
        if path.try_exists().map_err(io_error)? {
            if super::native::read_bounded(&path, MAX_MESSAGE)? == bytes {
                return Ok(());
            }
            if !recovery {
                return Err("conflicting staged delivery".into());
            }
            if self.delivery(&record)?.is_none() {
                return Err("missing previous recovery delivery".into());
            }
        }
        let tmp = self.path(key, "delivery-tmp")?;
        let mut f = OpenOptions::new()
            .write(true)
            .create_new(true)
            .mode(0o600)
            .open(&tmp)
            .map_err(io_error)?;
        f.write_all(&bytes)
            .and_then(|()| f.sync_all())
            .map_err(io_error)?;
        fs::rename(tmp, path).map_err(io_error)?;
        self.sync()
    }
    pub fn delivery(&self, record: &Record) -> Result<Option<Delivery>, String> {
        let path = self.path(&record.key, "delivery")?;
        if !path.try_exists().map_err(io_error)? {
            return Ok(None);
        }
        let d: Delivery = serde_json::from_slice(&super::native::read_bounded(&path, MAX_MESSAGE)?)
            .map_err(|_| "invalid staged delivery")?;
        if d.evidence.record != *record
            || !matches!(
                d.operation.as_str(),
                "result" | "reconciliationRequired" | "recovered"
            )
            || d.request_id.is_empty()
            || d.request_id.len() > 128
        {
            return Err("delivery identity mismatch".into());
        }
        Ok(Some(d))
    }
    pub fn clear_delivery(&self, key: &Key) -> Result<(), String> {
        let path = self.path(key, "delivery")?;
        if path.try_exists().map_err(io_error)? {
            fs::remove_file(path).map_err(io_error)?;
            self.sync()?;
        }
        Ok(())
    }
    pub fn pending(&self) -> Result<Vec<Record>, String> {
        let mut records = Vec::new();
        let mut count = 0;
        for e in fs::read_dir(&self.directory).map_err(io_error)? {
            let path = e.map_err(io_error)?.path();
            count += 1;
            if count > MAX_RECORDS {
                return Err("journal retention limit exceeded".into());
            }
            if path
                .file_name()
                .is_some_and(|n| n == "worker.lock" || n == "claim-inflight")
            {
                continue;
            }
            let ext = path.extension().and_then(|s| s.to_str());
            if matches!(ext, Some("launch-intent" | "launch-ack")) {
                // Historical markers remain beside the completed record. An
                // orphan or malformed marker is a fail-closed inventory error.
                let pending = path.with_extension("pending");
                let done = path.with_extension("done");
                let pending_exists = pending.try_exists().map_err(io_error)?;
                let done_exists = done.try_exists().map_err(io_error)?;
                if pending_exists == done_exists {
                    return Err("orphan or ambiguous launch marker".into());
                }
                let record: Record = serde_json::from_slice(&super::native::read_bounded(
                    if pending_exists { &pending } else { &done },
                    16 * 1024,
                )?)
                .map_err(|_| "invalid launch marker record")?;
                record.key.identity()?;
                if path != self.path(&record.key, ext.unwrap_or_default())? {
                    return Err("launch marker identity mismatch".into());
                }
                self.launch_stage(&record.key)?;
                continue;
            }
            if ext == Some("delivery") {
                let delivery: Delivery =
                    serde_json::from_slice(&super::native::read_bounded(&path, MAX_MESSAGE)?)
                        .map_err(|_| "invalid delivery object")?;
                if path != self.path(&delivery.evidence.record.key, "delivery")?
                    || !self.seen(&delivery.evidence.record.key)?
                {
                    return Err("orphan delivery object".into());
                }
                let done = self.path(&delivery.evidence.record.key, "done")?;
                if done.try_exists().map_err(io_error)? {
                    let completed: Record =
                        serde_json::from_slice(&super::native::read_bounded(&done, 16 * 1024)?)
                            .map_err(|_| "invalid completed delivery record")?;
                    if completed != delivery.evidence.record {
                        return Err("completed delivery identity conflict".into());
                    }
                    self.clear_delivery(&completed.key)?;
                }
                continue;
            }
            if !matches!(ext, Some("pending" | "done")) {
                return Err("unknown journal object".into());
            }
            let record: Record =
                serde_json::from_slice(&super::native::read_bounded(&path, 16 * 1024)?)
                    .map_err(|_| "invalid journal record; preserve for reconciliation")?;
            record.key.identity()?;
            if path != self.path(&record.key, ext.unwrap_or_default())? {
                return Err("journal identity mismatch".into());
            }
            if ext == Some("pending") {
                records.push(record);
            }
        }
        records.sort_by(|a, b| a.key.cmp(&b.key));
        Ok(records)
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::os::unix::fs::DirBuilderExt;
    #[test]
    fn lock_and_pending_marker_survive_restart() {
        let path = std::env::temp_dir().join(format!(
            "qd-w-journal-{}-{}",
            std::process::id(),
            std::time::SystemTime::now()
                .duration_since(std::time::UNIX_EPOCH)
                .unwrap()
                .as_nanos()
        ));
        fs::DirBuilder::new().mode(0o700).create(&path).unwrap();
        let uid = fs::metadata(&path).unwrap().uid();
        let record = Record {
            key: Key {
                execution_id: "e".into(),
                attempt_id: "a".into(),
                worker_id: "w".into(),
                fence_generation: 1,
            },
            researcher_id: "u".into(),
            revision_id: "r".into(),
            source_digest: "d".into(),
            environment_digest: "d".into(),
            entry_id: "main".into(),
            entry_path: "main.py".into(),
        };
        {
            let j = Journal::open(&path, uid).unwrap();
            assert!(Journal::open(&path, uid).is_err());
            j.begin(&record).unwrap();
            assert!(j.begin(&record).is_err());
            assert_eq!(j.pending().unwrap(), vec![record.clone()]);
            assert_eq!(j.launch_stage(&record.key).unwrap(), "unknown");
            assert!(j.record_launch_ack(&record).is_err());
            j.record_launch_intent(&record).unwrap();
            assert!(j.record_launch_intent(&record).is_err());
            assert_eq!(j.launch_stage(&record.key).unwrap(), "intent_only");
            let delivery = Delivery {
                request_id: "stable".into(),
                operation: "result".into(),
                evidence: Evidence::unlaunched(record.clone(), "StoppedBeforePreparation", false),
            };
            j.stage_delivery(&delivery).unwrap();
            j.stage_delivery(&delivery).unwrap();
        }
        {
            let j = Journal::open(&path, uid).unwrap();
            assert_eq!(j.pending().unwrap(), vec![record.clone()]);
            assert_eq!(j.delivery(&record).unwrap().unwrap().request_id, "stable");
            assert_eq!(j.launch_stage(&record.key).unwrap(), "intent_only");
            // A separate attempt would never use this record's marker. This
            // models the durable acknowledgement before ordinary completion.
            j.record_launch_ack(&record).unwrap();
            assert!(j.record_launch_ack(&record).is_err());
            assert_eq!(j.launch_stage(&record.key).unwrap(), "acknowledged");
            let replacement = Delivery {
                request_id: "recovered".into(),
                operation: "recovered".into(),
                evidence: Evidence::unlaunched(record.clone(), "RecoveredAfterWorkerLoss", false),
            };
            assert!(j.stage_delivery(&replacement).is_err());
            j.stage_recovery_delivery(&replacement).unwrap();
            assert_eq!(
                j.delivery(&record).unwrap().unwrap().request_id,
                "recovered"
            );
            j.complete(&record.key).unwrap();
            assert!(j.delivery(&record).unwrap().is_none());
            assert!(j.pending().unwrap().is_empty());
            assert!(j.seen(&record.key).unwrap());
            assert_eq!(j.launch_stage(&record.key).unwrap(), "acknowledged");
            assert!(j.record_launch_intent(&record).is_err());
        }
        {
            let j = Journal::open(&path, uid).unwrap();
            assert!(j.pending().unwrap().is_empty());
            assert_eq!(j.launch_stage(&record.key).unwrap(), "acknowledged");
            // An acknowledgement with no matching intent blocks admission.
            fs::remove_file(j.path(&record.key, "launch-intent").unwrap()).unwrap();
            assert!(j.pending().is_err());
        }
        fs::remove_dir_all(path).unwrap();
    }
}

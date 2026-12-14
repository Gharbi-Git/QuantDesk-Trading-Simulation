//! Ordered, retry-stable QEC output report candidates. Public publication and
//! trusted process/cleanup evidence resolution remain coordinator duties.
use super::contracts::Evidence;
use serde_json::{Value, json};
use sha2::{Digest, Sha256};

pub fn output_reports(evidence: &Evidence) -> Result<Vec<Value>, String> {
    if evidence.requires_reconciliation || !evidence.gate_released {
        return Ok(Vec::new());
    }
    // UTF-8 lossy text can expand by up to 3x relative to retained raw bytes.
    if evidence.stdout.len().saturating_add(evidence.stderr.len()) > 3 * 1024 * 1024 {
        return Err("output report budget exceeded".into());
    }
    let key = &evidence.record.key;
    let identity = format!(
        "{:x}",
        Sha256::digest(serde_json::to_vec(key).map_err(|_| "report key encoding")?)
    );
    let mut result = Vec::new();
    for (kind, mut text) in [
        ("STDOUT", evidence.stdout.as_str()),
        ("STDERR", evidence.stderr.as_str()),
    ] {
        while !text.is_empty() {
            let mut end = text.len().min(16 * 1024);
            while !text.is_char_boundary(end) {
                end -= 1;
            }
            let sequence = result.len() + 1;
            if sequence > 4096 {
                return Err("report sequence ceiling".into());
            }
            result.push(json!({"contractVersion":"1.0","executionId":key.execution_id,"attemptId":key.attempt_id,"fenceGeneration":key.fence_generation,"reportId":format!("w-{identity}-{sequence}"),"reportSequence":sequence,"type":kind,"payload":{"text":&text[..end]}}));
            text = &text[end..];
        }
    }
    Ok(result)
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::worker::contracts::{Key, Record};
    #[test]
    fn stable_bounded_unicode_and_no_uncertain_reports() {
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
        let mut e = Evidence::unlaunched(record, "Succeeded", false);
        e.gate_released = true;
        e.stdout = "é🙂".repeat(5000);
        e.stderr = "error".into();
        let reports = output_reports(&e).unwrap();
        assert_eq!(reports, output_reports(&e).unwrap());
        assert!(reports.len() > 2);
        for (i, r) in reports.iter().enumerate() {
            assert_eq!(r["reportSequence"], i + 1);
            assert!(r["payload"]["text"].as_str().unwrap().len() <= 16384);
        }
        let text = reports
            .iter()
            .filter(|r| r["type"] == "STDOUT")
            .map(|r| r["payload"]["text"].as_str().unwrap())
            .collect::<String>();
        assert_eq!(text, e.stdout);
        e.requires_reconciliation = true;
        assert!(output_reports(&e).unwrap().is_empty());
    }
}

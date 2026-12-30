use std::io::ErrorKind;

use quantdesk_strategy_runner::runtime::source_archive::MAX_COMPRESSED_BYTES;

use quantdesk_strategy_runner::runtime::source_provisioning_input::{
    HEADER_BYTES, MAX_METADATA_BYTES, MAX_SOURCE_INPUT_BYTES, read_source_input, write_source_input,
};

fn encode(metadata: &[u8], archive: &[u8]) -> Vec<u8> {
    let mut frame = Vec::new();

    write_source_input(&mut frame, metadata, archive).unwrap();

    frame
}

#[test]
fn preserves_exact_binary_payloads() {
    let metadata = b"{\"formatVersion\":\"1.0\"}";

    let archive = [0, 255, 1, 13, 10, 128, 0, 42];

    let frame = encode(metadata, &archive);

    let decoded = read_source_input(frame.as_slice()).unwrap();

    assert_eq!(decoded.metadata(), metadata);

    assert_eq!(decoded.archive(), archive);
}

#[test]
fn preserves_exact_protocol_header() {
    let frame = encode(b"abc", b"12345");

    assert_eq!(&frame[..8], b"QDSRC001");

    assert_eq!(&frame[8..12], &3_u32.to_be_bytes(),);

    assert_eq!(&frame[12..16], &5_u32.to_be_bytes(),);

    assert_eq!(frame.len(), HEADER_BYTES + 8);

    assert_eq!(&frame[16..], b"abc12345");
}

#[test]
fn rejects_unsupported_protocol_versions() {
    for version in *b"039X" {
        let mut frame = encode(b"metadata", b"archive");

        frame[7] = version;

        let error = read_source_input(frame.as_slice()).unwrap_err();

        assert_eq!(error.kind(), ErrorKind::InvalidInput);
    }
}

#[test]
fn rejects_incomplete_market_protocol_frame() {
    let mut frame = encode(b"metadata", b"archive");

    frame[7] = b'2';

    let error = read_source_input(frame.as_slice()).unwrap_err();

    assert_eq!(error.kind(), ErrorKind::UnexpectedEof);
}

#[test]
fn rejects_every_truncated_frame_prefix() {
    let frame = encode(b"metadata", b"archive");

    for length in 0..frame.len() {
        assert!(
            read_source_input(&frame[..length]).is_err(),
            "Accepted truncated frame: {length}",
        );
    }
}

#[test]
fn rejects_trailing_bytes_and_multiple_frames() {
    let original = encode(b"metadata", b"archive");

    let mut extended = original.clone();

    extended.push(0);

    assert!(read_source_input(extended.as_slice()).is_err(),);

    let mut duplicated = original.clone();

    duplicated.extend_from_slice(&original);

    assert!(read_source_input(duplicated.as_slice()).is_err(),);
}

#[test]
fn rejects_invalid_lengths_before_writing() {
    let metadata = vec![b'x'; MAX_METADATA_BYTES + 1];

    let archive = vec![0_u8; MAX_COMPRESSED_BYTES + 1];

    for (metadata_bytes, archive_bytes) in [
        (&[][..], &b"archive"[..]),
        (&b"metadata"[..], &[][..]),
        (&metadata[..], &b"archive"[..]),
        (&b"metadata"[..], &archive[..]),
    ] {
        let mut output = Vec::new();

        assert_eq!(
            write_source_input(&mut output, metadata_bytes, archive_bytes,)
                .unwrap_err()
                .kind(),
            ErrorKind::InvalidInput,
        );

        // No partial header should have been emitted.
        assert!(output.is_empty());
    }
}

#[test]
fn rejects_invalid_declared_lengths() {
    for (metadata_length, archive_length) in [
        (0_u32, 1_u32),
        (1, 0),
        (MAX_METADATA_BYTES as u32 + 1, 1),
        (1, MAX_COMPRESSED_BYTES as u32 + 1),
        (u32::MAX, u32::MAX),
    ] {
        let mut frame = b"QDSRC001".to_vec();

        frame.extend_from_slice(&metadata_length.to_be_bytes());

        frame.extend_from_slice(&archive_length.to_be_bytes());

        let error = read_source_input(frame.as_slice()).unwrap_err();

        assert_eq!(error.kind(), ErrorKind::InvalidInput,);
    }
}

#[test]
fn accepts_exact_maximum_frame_size() {
    let metadata = vec![b'm'; MAX_METADATA_BYTES];

    let archive = vec![b'a'; MAX_COMPRESSED_BYTES];

    let frame = encode(&metadata, &archive);

    assert_eq!(frame.len(), MAX_SOURCE_INPUT_BYTES,);

    assert_eq!(MAX_SOURCE_INPUT_BYTES, 8_392_720,);

    let decoded = read_source_input(frame.as_slice()).unwrap();

    assert_eq!(decoded.metadata(), metadata);

    assert_eq!(decoded.archive(), archive);
}

// Actual Linux provisioning executable integration.
//
// These tests transmit real archive bytes through
// stdin. No host input directory or Docker socket
// is necessary for the plan operation.

#[cfg(target_os = "linux")]
mod linux_helper {
    use super::*;

    use std::io::Write;
    use std::process::{Command, Output, Stdio};

    use serde_json::Value;

    const PORTABLE_ARCHIVE: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

    const PORTABLE_METADATA: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

    const COMPRESSIBLE_ARCHIVE: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

    const COMPRESSIBLE_METADATA: &[u8] =
        include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

    fn digest(metadata: &[u8]) -> String {
        let document: Value = serde_json::from_slice(metadata).unwrap();

        document["digest"].as_str().unwrap().to_owned()
    }

    fn run_helper(frame: &[u8], archive_digest: &str, entry_id: &str, entry_path: &str) -> Output {
        let mut child = Command::new(env!("CARGO_BIN_EXE_source-provisioner"))
            .args([
                "plan",
                "test-engine",
                "execution-e53c",
                "attempt-e53c",
                "worker-e53c",
                "1",
                archive_digest,
                entry_id,
                entry_path,
                "--stdin",
            ])
            .stdin(Stdio::piped())
            .stdout(Stdio::piped())
            .stderr(Stdio::piped())
            .spawn()
            .unwrap();

        // Close the pipe explicitly after transmitting
        // the frame so the helper can establish EOF.
        let mut input = child.stdin.take().unwrap();

        let write_result = input.write_all(frame);

        drop(input);

        let output = child.wait_with_output().unwrap();

        if output.status.success() {
            write_result.unwrap();
        }

        output
    }

    fn verify_plan(metadata: &[u8], archive: &[u8], entry_id: &str, entry_path: &str) {
        let expected_digest = digest(metadata);

        let frame = encode(metadata, archive);

        let output = run_helper(&frame, &expected_digest, entry_id, entry_path);

        assert!(
            output.status.success(),
            "{}",
            String::from_utf8_lossy(&output.stderr),
        );

        assert!(output.stderr.is_empty());

        let document: Value = serde_json::from_slice(&output.stdout).unwrap();

        assert_eq!(document["archiveDigest"], expected_digest,);

        assert_eq!(
            document["workspaceSubpath"],
            "attempt-attempt-e53c/workspace",
        );

        assert_eq!(document["labels"]["io.quantdesk.source.entry-id"], entry_id,);

        assert_eq!(
            document["labels"]["io.quantdesk.source.entry-path"],
            entry_path,
        );

        assert!(
            document["volumeName"]
                .as_str()
                .unwrap()
                .starts_with("quantdesk-m05-source-"),
        );
    }

    #[test]
    fn actual_helper_accepts_portable_archive_over_stdin() {
        verify_plan(
            PORTABLE_METADATA,
            PORTABLE_ARCHIVE,
            "analysis",
            "models/analyse_é.py",
        );
    }

    #[test]
    fn actual_helper_accepts_second_archive_over_stdin() {
        verify_plan(
            COMPRESSIBLE_METADATA,
            COMPRESSIBLE_ARCHIVE,
            "repetitive",
            "repetitive.py",
        );
    }

    #[test]
    fn actual_helper_rejects_digest_substitution() {
        let frame = encode(PORTABLE_METADATA, PORTABLE_ARCHIVE);

        let output = run_helper(
            &frame,
            &format!("sha256:{}", "0".repeat(64)),
            "main",
            "main.py",
        );

        assert_eq!(output.status.code(), Some(1),);

        assert!(output.stdout.is_empty());
    }

    #[test]
    fn actual_helper_rejects_truncated_source_input() {
        let mut frame = encode(PORTABLE_METADATA, PORTABLE_ARCHIVE);

        frame.pop();

        let output = run_helper(&frame, &digest(PORTABLE_METADATA), "main", "main.py");

        assert_eq!(output.status.code(), Some(1),);

        assert!(output.stdout.is_empty());
    }
}

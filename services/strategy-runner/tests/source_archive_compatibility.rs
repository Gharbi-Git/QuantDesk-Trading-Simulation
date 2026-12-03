use quantdesk_strategy_runner::runtime::source_archive::{
    ArchiveMetadata, MAX_COMPRESSED_BYTES, MAX_ENTRIES, MAX_EXPANDED_BYTES, compute_archive_digest,
    validate_source_archive,
};

const PORTABLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.zip");

const PORTABLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/portable.json");

const COMPRESSIBLE_ARCHIVE: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.zip");

const COMPRESSIBLE_METADATA: &[u8] =
    include_bytes!("../../../tests/contracts/fixtures/source-archives/v1/compressible.json");

fn portable_metadata() -> ArchiveMetadata {
    ArchiveMetadata::from_json(PORTABLE_METADATA).unwrap()
}

fn updated_metadata(bytes: &[u8]) -> ArchiveMetadata {
    let mut metadata = portable_metadata();

    metadata.digest = compute_archive_digest(bytes);

    metadata.compressed_size_bytes = bytes.len();

    metadata
}

fn central_directory_offset(archive: &[u8]) -> usize {
    let end = archive.len() - 22;

    u32::from_le_bytes(archive[end + 16..end + 20].try_into().unwrap()) as usize
}

fn write_u16(bytes: &mut [u8], offset: usize, value: u16) {
    bytes[offset..offset + 2].copy_from_slice(&value.to_le_bytes());
}

fn write_u32(bytes: &mut [u8], offset: usize, value: u32) {
    bytes[offset..offset + 4].copy_from_slice(&value.to_le_bytes());
}

#[test]
fn portable_archive_matches_m03_fixture() {
    let metadata = portable_metadata();

    let archive = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap();

    assert_eq!(archive.entry_count(), 7);

    assert_eq!(archive.expanded_size_bytes(), 547);

    assert_eq!(archive.digest(), metadata.digest);

    assert_eq!(
        archive.entry("source/main.py"),
        Some(b"print('QuantDesk')\n".as_slice())
    );

    assert_eq!(archive.entry("source/empty.py"), Some(b"".as_slice()));

    assert_eq!(archive.entry("source/models/"), Some(b"".as_slice()));

    assert_eq!(
        archive.entry("source/models/empty_folder/"),
        Some(b"".as_slice())
    );

    assert_eq!(
        archive.entry("source/requirements.txt"),
        Some(b"numpy\n".as_slice())
    );
}

#[test]
fn unicode_source_is_preserved_exactly() {
    let archive = validate_source_archive(PORTABLE_ARCHIVE, &portable_metadata()).unwrap();

    let expected = concat!(
        "# Analyse financi\u{00e8}re ",
        "\u{2014} \u{0394}, \u{03c3}, ",
        "\u{20ac}\r\n",
        "message = '\u{4f60}\u{597d}'\r\n"
    );

    assert_eq!(
        archive.entry("source/models/analyse_\u{00e9}.py"),
        Some(expected.as_bytes())
    );
}

#[test]
fn manifest_is_available_without_extraction() {
    let archive = validate_source_archive(PORTABLE_ARCHIVE, &portable_metadata()).unwrap();

    let manifest: serde_json::Value = serde_json::from_slice(archive.manifest_bytes()).unwrap();

    assert_eq!(manifest["formatVersion"], "1.0");

    assert_eq!(manifest["nodes"].as_array().unwrap().len(), 6);
}

#[test]
fn compressible_archive_matches_m03_fixture() {
    let metadata = ArchiveMetadata::from_json(COMPRESSIBLE_METADATA).unwrap();

    let archive = validate_source_archive(COMPRESSIBLE_ARCHIVE, &metadata).unwrap();

    assert_eq!(archive.entry_count(), 2);

    assert_eq!(archive.expanded_size_bytes(), 131_178);

    let content = archive.entry("source/repetitive.py").unwrap();

    assert_eq!(content.len(), 128 * 1024);

    assert!(content.iter().all(|byte| *byte == b'x'));
}

#[test]
fn rejects_modified_archive_digest() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    bytes[0] ^= 1;

    let error = validate_source_archive(&bytes, &portable_metadata()).unwrap_err();

    assert_eq!(error.to_string(), "Source archive SHA-256 mismatch.");
}

#[test]
fn rejects_unsupported_format_version() {
    let mut metadata = portable_metadata();

    metadata.format_version = "2.0".to_owned();

    assert!(validate_source_archive(PORTABLE_ARCHIVE, &metadata,).is_err());
}

#[test]
fn rejects_compressed_size_mismatch() {
    let mut metadata = portable_metadata();

    metadata.compressed_size_bytes += 1;

    assert!(validate_source_archive(PORTABLE_ARCHIVE, &metadata,).is_err());
}

#[test]
fn rejects_expanded_size_mismatch() {
    let mut metadata = portable_metadata();

    metadata.uncompressed_size_bytes += 1;

    assert!(validate_source_archive(PORTABLE_ARCHIVE, &metadata,).is_err());
}

#[test]
fn rejects_entry_count_mismatch() {
    let mut metadata = portable_metadata();

    metadata.entry_count += 1;

    assert!(validate_source_archive(PORTABLE_ARCHIVE, &metadata,).is_err());
}

#[test]
fn rejects_excessive_entry_count() {
    let mut metadata = portable_metadata();

    metadata.entry_count = MAX_ENTRIES + 1;

    assert!(validate_source_archive(PORTABLE_ARCHIVE, &metadata,).is_err());
}

#[test]
fn rejects_excessive_expanded_size() {
    let mut metadata = portable_metadata();

    metadata.uncompressed_size_bytes = MAX_EXPANDED_BYTES + 1;

    assert!(validate_source_archive(PORTABLE_ARCHIVE, &metadata,).is_err());
}

#[test]
fn rejects_excessive_compression_ratio() {
    let mut metadata = portable_metadata();

    metadata.uncompressed_size_bytes = PORTABLE_ARCHIVE.len() * 100 + 1;

    let error = validate_source_archive(PORTABLE_ARCHIVE, &metadata).unwrap_err();

    assert_eq!(
        error.to_string(),
        "Archive compression ratio exceeds its limit."
    );
}

#[test]
fn rejects_excessive_compressed_size() {
    let bytes = vec![0; MAX_COMPRESSED_BYTES + 1];

    assert!(validate_source_archive(&bytes, &portable_metadata(),).is_err());
}

#[test]
fn rejects_encrypted_entry_flags() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    let central = central_directory_offset(&bytes);

    write_u16(&mut bytes, 6, 0x0801);

    write_u16(&mut bytes, central + 8, 0x0801);

    let metadata = updated_metadata(&bytes);

    assert!(validate_source_archive(&bytes, &metadata,).is_err());
}

#[test]
fn rejects_external_file_attributes() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    let central = central_directory_offset(&bytes);

    write_u32(&mut bytes, central + 38, 0xA1FF0000);

    let metadata = updated_metadata(&bytes);

    let error = validate_source_archive(&bytes, &metadata).unwrap_err();

    assert_eq!(error.to_string(), "Unsupported ZIP external attributes.");
}

#[test]
fn rejects_local_and_central_crc_mismatch() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    bytes[14] ^= 1;

    let metadata = updated_metadata(&bytes);

    let error = validate_source_archive(&bytes, &metadata).unwrap_err();

    assert_eq!(error.to_string(), "ZIP CRC fields do not match.");
}

#[test]
fn rejects_incorrect_entry_crc_even_when_headers_match() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    let central = central_directory_offset(&bytes);

    let original = u32::from_le_bytes(bytes[14..18].try_into().unwrap());

    let incorrect = original ^ 1;

    write_u32(&mut bytes, 14, incorrect);

    write_u32(&mut bytes, central + 16, incorrect);

    let metadata = updated_metadata(&bytes);

    let error = validate_source_archive(&bytes, &metadata).unwrap_err();

    assert_eq!(error.to_string(), "ZIP entry CRC32 verification failed.");
}

#[test]
fn rejects_local_and_central_filename_mismatch() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    bytes[30] = b'X';

    let metadata = updated_metadata(&bytes);

    let error = validate_source_archive(&bytes, &metadata).unwrap_err();

    assert_eq!(
        error.to_string(),
        "ZIP local and central filenames do not match."
    );
}

#[test]
fn rejects_invalid_local_record_offset() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    let central = central_directory_offset(&bytes);

    write_u32(&mut bytes, central + 42, 1);

    let metadata = updated_metadata(&bytes);

    assert!(validate_source_archive(&bytes, &metadata,).is_err());
}

#[test]
fn rejects_zip64_extraction_version() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    let central = central_directory_offset(&bytes);

    write_u16(&mut bytes, 4, 45);

    write_u16(&mut bytes, central + 6, 45);

    let metadata = updated_metadata(&bytes);

    assert!(validate_source_archive(&bytes, &metadata,).is_err());
}

#[test]
fn rejects_unexpected_compression_method() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    let central = central_directory_offset(&bytes);

    write_u16(&mut bytes, 8, 99);

    write_u16(&mut bytes, central + 10, 99);

    let metadata = updated_metadata(&bytes);

    assert!(validate_source_archive(&bytes, &metadata,).is_err());
}

#[test]
fn rejects_truncated_archive() {
    let bytes = &PORTABLE_ARCHIVE[..PORTABLE_ARCHIVE.len() - 1];

    let metadata = updated_metadata(bytes);

    assert!(validate_source_archive(bytes, &metadata,).is_err());
}

#[test]
fn rejects_trailing_archive_bytes() {
    let mut bytes = PORTABLE_ARCHIVE.to_vec();

    bytes.extend_from_slice(b"unexpected");

    let metadata = updated_metadata(&bytes);

    assert!(validate_source_archive(&bytes, &metadata,).is_err());
}

#[test]
fn rejects_hidden_archive_prefix() {
    let mut bytes = vec![0];

    bytes.extend_from_slice(PORTABLE_ARCHIVE);

    let metadata = updated_metadata(&bytes);

    assert!(validate_source_archive(&bytes, &metadata,).is_err());
}

#[test]
fn rejects_every_truncated_fixture_prefix() {
    for length in 0..PORTABLE_ARCHIVE.len() {
        let bytes = &PORTABLE_ARCHIVE[..length];

        let metadata = updated_metadata(bytes);

        assert!(
            validate_source_archive(bytes, &metadata,).is_err(),
            "Unexpected acceptance of prefix length {length}"
        );
    }
}

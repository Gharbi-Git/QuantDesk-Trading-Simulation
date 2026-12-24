//! Binary validation for QuantDesk M03 source archives.
//!
//! Phase 6.3A validates archive integrity, ZIP structure,
//! decompression limits and entry checksums.
//!
//! Binary validation does not establish that a manifest
//! represents a valid workspace.
//!
//! This module must not extract archive entries to disk.
//! Workspace hierarchy and portable path validation are
//! implemented in subsequent checkpoints.

use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;

use flate2::{Decompress, FlushDecompress, Status};
use serde::Deserialize;
use sha2::{Digest, Sha256};

pub const FORMAT_VERSION: &str = "1.0";
pub const NATIVE_FORMAT_VERSION: &str = "2.0";

pub const MANIFEST_PATH: &str = "manifest.json";
pub const SOURCE_PREFIX: &str = "source/";

pub const MAX_COMPRESSED_BYTES: usize = 8 * 1024 * 1024;
pub const MAX_EXPANDED_BYTES: usize = 32 * 1024 * 1024;
pub const MAX_FILE_BYTES: usize = 2 * 1024 * 1024;
pub const MAX_MANIFEST_BYTES: usize = 1024 * 1024;
pub const MAX_COMPRESSION_RATIO: usize = 100;
pub const MAX_ENTRIES: usize = 512;
pub const MAX_NODES: usize = 511;

const LOCAL_HEADER_SIGNATURE: u32 = 0x04034B50;
const CENTRAL_HEADER_SIGNATURE: u32 = 0x02014B50;
const END_SIGNATURE: u32 = 0x06054B50;

const LOCAL_HEADER_SIZE: usize = 30;
const CENTRAL_HEADER_SIZE: usize = 46;
const END_RECORD_SIZE: usize = 22;

const UTF8_FLAG: u16 = 0x0800;

const STORED_METHOD: u16 = 0;
const DEFLATE_METHOD: u16 = 8;

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ArchiveError {
    message: &'static str,
}

impl ArchiveError {
    fn new(message: &'static str) -> Self {
        Self { message }
    }
}

impl fmt::Display for ArchiveError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        formatter.write_str(self.message)
    }
}

impl Error for ArchiveError {}

pub type ArchiveResult<T> = Result<T, ArchiveError>;

#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(rename_all = "camelCase", deny_unknown_fields)]
pub struct ArchiveMetadata {
    pub format_version: String,
    pub digest: String,
    pub compressed_size_bytes: usize,
    pub uncompressed_size_bytes: usize,
    pub entry_count: usize,
}

impl ArchiveMetadata {
    /// Parses the existing M03 archive metadata format.
    ///
    /// The caller must obtain the metadata through a
    /// trusted and authorized infrastructure boundary.
    pub fn from_json(bytes: &[u8]) -> ArchiveResult<Self> {
        require(
            !bytes.is_empty() && bytes.len() <= 4096,
            "Invalid archive metadata document size.",
        )?;

        serde_json::from_slice(bytes)
            .map_err(|_| ArchiveError::new("Invalid archive metadata JSON."))
    }
}

/// Archive entries that have passed binary validation.
///
/// Entry names are not yet approved filesystem paths.
///
/// No extraction or execution operation is exposed
/// by this type.

#[derive(Debug)]
pub struct BinaryValidatedArchive {
    entries: BTreeMap<String, Vec<u8>>,
    digest: String,
    expanded_size_bytes: usize,
    format_version: String,
}

impl BinaryValidatedArchive {
    pub fn format_version(&self) -> &str {
        &self.format_version
    }

    pub fn digest(&self) -> &str {
        &self.digest
    }

    pub fn entry_count(&self) -> usize {
        self.entries.len()
    }

    pub fn expanded_size_bytes(&self) -> usize {
        self.expanded_size_bytes
    }

    pub fn entry(&self, name: &str) -> Option<&[u8]> {
        self.entries.get(name).map(Vec::as_slice)
    }

    pub fn entries(&self) -> impl Iterator<Item = (&str, &[u8])> {
        self.entries
            .iter()
            .map(|(name, bytes)| (name.as_str(), bytes.as_slice()))
    }

    pub fn manifest_bytes(&self) -> &[u8] {
        self.entries
            .get(MANIFEST_PATH)
            .expect("Validated archive must contain manifest.json.")
            .as_slice()
    }
}

#[derive(Debug)]
struct EntryDescriptor {
    name: String,
    method: u16,
    crc32: u32,
    compressed_size: usize,
    expanded_size: usize,
    data_offset: usize,
}
/// Computes the canonical M03 SHA-256 digest representation.
pub fn compute_archive_digest(bytes: &[u8]) -> String {
    format!("sha256:{:x}", Sha256::digest(bytes))
}
/// Validates archive metadata, binary structure and contents.
///
/// The caller must supply authorized archive bytes and
/// independently trusted metadata.
///
/// A successful result is not authorization to execute
/// or materialize the contained source.
pub fn validate_source_archive(
    bytes: &[u8],
    metadata: &ArchiveMetadata,
) -> ArchiveResult<BinaryValidatedArchive> {
    validate_metadata(bytes, metadata)?;

    let descriptors = inspect_zip_structure(bytes, metadata)?;

    let mut entries = BTreeMap::new();

    for descriptor in descriptors {
        let content = decode_entry(bytes, &descriptor)?;

        require(
            (metadata.format_version == NATIVE_FORMAT_VERSION && descriptor.name != MANIFEST_PATH)
                || std::str::from_utf8(&content).is_ok(),
            "Archive entry contains invalid UTF-8.",
        )?;

        let previous = entries.insert(descriptor.name, content);

        require(previous.is_none(), "Duplicate ZIP entry name.")?;
    }

    require(
        entries.contains_key(MANIFEST_PATH),
        "Source archive manifest is missing.",
    )?;

    let expanded_size_bytes = entries.values().map(Vec::len).sum::<usize>();

    require(
        expanded_size_bytes == metadata.uncompressed_size_bytes,
        "Expanded archive size mismatch.",
    )?;

    Ok(BinaryValidatedArchive {
        entries,
        digest: metadata.digest.clone(),
        expanded_size_bytes,
        format_version: metadata.format_version.clone(),
    })
}

fn validate_metadata(bytes: &[u8], metadata: &ArchiveMetadata) -> ArchiveResult<()> {
    require(
        matches!(
            metadata.format_version.as_str(),
            FORMAT_VERSION | NATIVE_FORMAT_VERSION
        ),
        "Unsupported source archive format version.",
    )?;

    require(
        bytes.len() >= END_RECORD_SIZE && bytes.len() <= MAX_COMPRESSED_BYTES,
        "Invalid compressed archive size.",
    )?;

    require(
        metadata.compressed_size_bytes == bytes.len(),
        "Compressed archive size mismatch.",
    )?;

    require(
        metadata.uncompressed_size_bytes > 0
            && metadata.uncompressed_size_bytes <= MAX_EXPANDED_BYTES,
        "Invalid expanded archive size.",
    )?;

    require(
        metadata.entry_count > 0 && metadata.entry_count <= MAX_ENTRIES,
        "Invalid archive entry count.",
    )?;

    require(
        metadata.uncompressed_size_bytes <= bytes.len() * MAX_COMPRESSION_RATIO,
        "Archive compression ratio exceeds its limit.",
    )?;

    require(
        compute_archive_digest(bytes) == metadata.digest,
        "Source archive SHA-256 mismatch.",
    )?;

    Ok(())
}

fn inspect_zip_structure(
    bytes: &[u8],
    metadata: &ArchiveMetadata,
) -> ArchiveResult<Vec<EntryDescriptor>> {
    let end_offset = bytes.len() - END_RECORD_SIZE;

    let end = checked_slice(bytes, end_offset, END_RECORD_SIZE)?;

    require(
        read_u32(end, 0)? == END_SIGNATURE,
        "Invalid ZIP end record.",
    )?;

    require(
        read_u16(end, 4)? == 0 && read_u16(end, 6)? == 0,
        "Multi-volume ZIP archives are unsupported.",
    )?;

    let disk_count = usize::from(read_u16(end, 8)?);

    let total_count = usize::from(read_u16(end, 10)?);

    require(
        disk_count == total_count && total_count == metadata.entry_count,
        "ZIP entry count mismatch.",
    )?;

    require(
        read_u16(end, 20)? == 0,
        "ZIP archive comments are unsupported.",
    )?;

    let central_size = read_u32(end, 12)? as usize;

    let central_offset = read_u32(end, 16)? as usize;

    require(
        central_offset <= end_offset,
        "Invalid ZIP central directory offset.",
    )?;

    require(
        central_size == end_offset - central_offset,
        "Invalid ZIP central directory size.",
    )?;

    let central = checked_slice(bytes, central_offset, central_size)?;

    let local = checked_slice(bytes, 0, central_offset)?;

    let mut descriptors = Vec::with_capacity(total_count);

    let mut names = std::collections::BTreeSet::new();

    let mut central_position = 0usize;
    let mut next_local_offset = 0usize;
    let mut expanded_total = 0usize;

    for _ in 0..total_count {
        let header = checked_slice(central, central_position, CENTRAL_HEADER_SIZE)?;

        require(
            read_u32(header, 0)? == CENTRAL_HEADER_SIGNATURE,
            "Invalid ZIP central directory signature.",
        )?;

        let version = read_u16(header, 6)?;
        let flags = read_u16(header, 8)?;
        let method = read_u16(header, 10)?;
        let timestamp = read_u32(header, 12)?;
        let crc32 = read_u32(header, 16)?;

        let compressed_size = read_u32(header, 20)? as usize;

        let expanded_size = read_u32(header, 24)? as usize;

        let name_length = usize::from(read_u16(header, 28)?);

        let extra_length = read_u16(header, 30)?;

        let comment_length = read_u16(header, 32)?;

        let disk_number = read_u16(header, 34)?;

        let external_attributes = read_u32(header, 38)?;

        let local_offset = read_u32(header, 42)? as usize;

        require(
            (10..=20).contains(&version),
            "Unsupported ZIP extraction version.",
        )?;

        require(
            flags & !UTF8_FLAG == 0,
            "Unsupported ZIP general-purpose flags.",
        )?;

        require(
            method == STORED_METHOD || method == DEFLATE_METHOD,
            "Unsupported ZIP compression method.",
        )?;

        require(
            method != STORED_METHOD || compressed_size == expanded_size,
            "Invalid stored ZIP entry sizes.",
        )?;

        require(
            disk_number == 0,
            "Multi-volume ZIP entries are unsupported.",
        )?;

        require(
            extra_length == 0 && comment_length == 0,
            "ZIP extra fields and comments are unsupported.",
        )?;

        require(
            external_attributes == 0,
            "Unsupported ZIP external attributes.",
        )?;

        require(name_length > 0, "ZIP entry name is empty.")?;

        let name_offset = central_position + CENTRAL_HEADER_SIZE;

        let name_bytes = checked_slice(central, name_offset, name_length)?;

        if flags & UTF8_FLAG == 0 {
            require(
                name_bytes.is_ascii(),
                "Non-ASCII ZIP name without UTF-8 flag.",
            )?;
        }

        let name = std::str::from_utf8(name_bytes)
            .map_err(|_| ArchiveError::new("Invalid UTF-8 ZIP entry name."))?;

        require(!name.contains('\0'), "ZIP entry name contains NUL.")?;

        require(names.insert(name.to_owned()), "Duplicate ZIP entry name.")?;

        let is_manifest = name == MANIFEST_PATH;

        require(
            is_manifest || name.starts_with(SOURCE_PREFIX),
            "Unexpected ZIP entry namespace.",
        )?;

        let is_directory = name.ends_with('/');

        require(
            !is_directory || expanded_size == 0,
            "Directory entry contains source bytes.",
        )?;

        let maximum_length = if is_manifest {
            MAX_MANIFEST_BYTES
        } else {
            MAX_FILE_BYTES
        };

        require(
            expanded_size <= maximum_length,
            "ZIP entry exceeds its expanded size limit.",
        )?;

        require(
            compressed_size <= bytes.len(),
            "Invalid compressed ZIP entry size.",
        )?;

        expanded_total = expanded_total
            .checked_add(expanded_size)
            .ok_or_else(|| ArchiveError::new("Expanded ZIP size overflow."))?;

        require(
            expanded_total <= MAX_EXPANDED_BYTES,
            "ZIP exceeds its expanded size limit.",
        )?;

        require(
            expanded_total <= metadata.uncompressed_size_bytes,
            "ZIP exceeds declared expanded size.",
        )?;

        // Local records must be contiguous and appear
        // in the same order as central directory entries.

        require(
            local_offset == next_local_offset,
            "Invalid ZIP local record offset.",
        )?;

        let local_header = checked_slice(local, local_offset, LOCAL_HEADER_SIZE)?;

        require(
            read_u32(local_header, 0)? == LOCAL_HEADER_SIGNATURE,
            "Invalid ZIP local header signature.",
        )?;

        require(
            read_u16(local_header, 4)? == version,
            "ZIP extraction versions do not match.",
        )?;

        require(
            read_u16(local_header, 6)? == flags,
            "ZIP flags do not match.",
        )?;

        require(
            read_u16(local_header, 8)? == method,
            "ZIP compression methods do not match.",
        )?;

        require(
            read_u32(local_header, 10)? == timestamp,
            "ZIP entry timestamps do not match.",
        )?;

        require(
            read_u32(local_header, 14)? == crc32,
            "ZIP CRC fields do not match.",
        )?;

        require(
            read_u32(local_header, 18)? as usize == compressed_size
                && read_u32(local_header, 22)? as usize == expanded_size,
            "ZIP entry size fields do not match.",
        )?;

        let local_name_length = usize::from(read_u16(local_header, 26)?);

        let local_extra_length = read_u16(local_header, 28)?;

        require(
            local_name_length == name_length && local_extra_length == 0,
            "Invalid ZIP local header lengths.",
        )?;

        let local_name_offset = local_offset + LOCAL_HEADER_SIZE;

        let local_name = checked_slice(local, local_name_offset, local_name_length)?;

        require(
            local_name == name_bytes,
            "ZIP local and central filenames do not match.",
        )?;

        let data_offset = local_name_offset + local_name_length;

        checked_slice(local, data_offset, compressed_size)?;

        next_local_offset = data_offset + compressed_size;

        central_position = name_offset + name_length;

        descriptors.push(EntryDescriptor {
            name: name.to_owned(),
            method,
            crc32,
            compressed_size,
            expanded_size,
            data_offset,
        });
    }

    require(
        central_position == central.len(),
        "Unexpected central directory content.",
    )?;

    require(
        next_local_offset == local.len(),
        "Unexpected bytes between ZIP records.",
    )?;

    require(
        expanded_total == metadata.uncompressed_size_bytes,
        "ZIP expanded size metadata mismatch.",
    )?;

    require(
        names.contains(MANIFEST_PATH),
        "Source archive manifest is missing.",
    )?;

    Ok(descriptors)
}

fn decode_entry(archive: &[u8], descriptor: &EntryDescriptor) -> ArchiveResult<Vec<u8>> {
    let compressed = checked_slice(archive, descriptor.data_offset, descriptor.compressed_size)?;

    let content = match descriptor.method {
        STORED_METHOD => {
            require(
                compressed.len() == descriptor.expanded_size,
                "Invalid stored entry length.",
            )?;

            compressed.to_vec()
        }

        DEFLATE_METHOD => decode_deflate(compressed, descriptor.expanded_size)?,

        _ => {
            return Err(ArchiveError::new("Unsupported ZIP compression method."));
        }
    };

    require(
        content.len() == descriptor.expanded_size,
        "Decoded ZIP entry length mismatch.",
    )?;

    require(
        crc32fast::hash(&content) == descriptor.crc32,
        "ZIP entry CRC32 verification failed.",
    )?;

    Ok(content)
}

fn decode_deflate(compressed: &[u8], expected_size: usize) -> ArchiveResult<Vec<u8>> {
    require(
        expected_size <= MAX_FILE_BYTES,
        "Invalid Deflate output limit.",
    )?;

    // Allocate one additional byte to detect expansion
    // beyond the already validated declared size.
    //
    // No unbounded decompression buffer is used.

    let mut output = vec![0u8; expected_size + 1];

    let mut decoder = Decompress::new(false);

    let status = decoder
        .decompress(compressed, &mut output, FlushDecompress::Finish)
        .map_err(|_| ArchiveError::new("Invalid Deflate stream."))?;

    require(
        status == Status::StreamEnd,
        "Deflate stream did not finish within its output limit.",
    )?;

    require(
        decoder.total_in() == compressed.len() as u64,
        "Deflate stream contains unexpected trailing bytes.",
    )?;

    require(
        decoder.total_out() == expected_size as u64,
        "Deflate expanded size mismatch.",
    )?;

    output.truncate(expected_size);

    Ok(output)
}

fn checked_slice(bytes: &[u8], offset: usize, length: usize) -> ArchiveResult<&[u8]> {
    let end = offset
        .checked_add(length)
        .ok_or_else(|| ArchiveError::new("ZIP binary offset overflow."))?;

    bytes
        .get(offset..end)
        .ok_or_else(|| ArchiveError::new("ZIP binary field exceeds its bounds."))
}

fn read_u16(bytes: &[u8], offset: usize) -> ArchiveResult<u16> {
    let field = checked_slice(bytes, offset, 2)?;

    Ok(u16::from_le_bytes([field[0], field[1]]))
}

fn read_u32(bytes: &[u8], offset: usize) -> ArchiveResult<u32> {
    let field = checked_slice(bytes, offset, 4)?;

    Ok(u32::from_le_bytes([field[0], field[1], field[2], field[3]]))
}

fn require(condition: bool, message: &'static str) -> ArchiveResult<()> {
    if condition {
        Ok(())
    } else {
        Err(ArchiveError::new(message))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    use flate2::Compression;
    use flate2::write::DeflateEncoder;
    use std::io::Write;

    fn compress(bytes: &[u8]) -> Vec<u8> {
        let mut encoder = DeflateEncoder::new(Vec::new(), Compression::default());

        encoder.write_all(bytes).unwrap();
        encoder.finish().unwrap()
    }

    #[test]
    fn sha256_representation_is_canonical() {
        assert_eq!(
            compute_archive_digest(b"abc"),
            concat!(
                "sha256:",
                "ba7816bf8f01cfea414140de5dae2223",
                "b00361a396177a9cb410ff61f20015ad"
            )
        );
    }

    #[test]
    fn deflate_preserves_content() {
        let content = b"QuantDesk source";

        let compressed = compress(content);

        assert_eq!(
            decode_deflate(&compressed, content.len(),).unwrap(),
            content
        );
    }

    #[test]
    fn deflate_accepts_empty_content() {
        let compressed = compress(b"");

        assert!(decode_deflate(&compressed, 0,).unwrap().is_empty());
    }

    #[test]
    fn deflate_rejects_oversized_expansion() {
        let content = vec![b'x'; 65_536];

        let compressed = compress(&content);

        assert!(decode_deflate(&compressed, 128,).is_err());
    }

    #[test]
    fn deflate_rejects_short_expansion() {
        let compressed = compress(b"abc");

        assert!(decode_deflate(&compressed, 10,).is_err());
    }

    #[test]
    fn deflate_rejects_trailing_bytes() {
        let mut compressed = compress(b"abc");

        compressed.extend_from_slice(b"unexpected");

        assert!(decode_deflate(&compressed, 3,).is_err());
    }

    #[test]
    fn deflate_rejects_truncated_stream() {
        let mut compressed = compress(b"QuantDesk");

        compressed.truncate(compressed.len() - 1);

        assert!(decode_deflate(&compressed, 9,).is_err());
    }

    #[test]
    fn checked_slice_rejects_out_of_bounds() {
        assert!(checked_slice(b"abc", 2, 10,).is_err());
    }

    #[test]
    fn checked_slice_rejects_integer_overflow() {
        assert!(checked_slice(b"abc", usize::MAX, 1,).is_err());
    }

    #[test]
    fn metadata_rejects_duplicate_properties() {
        let document = br#"{
            "formatVersion": "1.0",
            "formatVersion": "1.0",
            "digest": "invalid",
            "compressedSizeBytes": 100,
            "uncompressedSizeBytes": 100,
            "entryCount": 1
        }"#;

        assert!(ArchiveMetadata::from_json(document,).is_err());
    }

    #[test]
    fn metadata_rejects_unknown_properties() {
        let document = br#"{
            "formatVersion": "1.0",
            "digest": "invalid",
            "compressedSizeBytes": 100,
            "uncompressedSizeBytes": 100,
            "entryCount": 1,
            "unexpected": true
        }"#;

        assert!(ArchiveMetadata::from_json(document,).is_err());
    }
}

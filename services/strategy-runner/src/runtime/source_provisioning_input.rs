//! Bounded binary transfer of immutable M03 source input.
//!
//! This protocol transports bytes only.
//! It does not authorize execution or validate ZIP
//! structure, archive integrity or workspace hierarchy.

use std::io::{self, Read, Write};

use super::source_archive::MAX_COMPRESSED_BYTES;

const MAGIC: &[u8; 8] = b"QDSRC001";

pub const MAX_METADATA_BYTES: usize = 4096;

pub const HEADER_BYTES: usize = 16;

pub const MAX_SOURCE_INPUT_BYTES: usize = HEADER_BYTES + MAX_METADATA_BYTES + MAX_COMPRESSED_BYTES;

#[derive(Debug, PartialEq, Eq)]
pub struct SourceProvisioningInput {
    metadata: Vec<u8>,
    archive: Vec<u8>,
}

impl SourceProvisioningInput {
    pub fn metadata(&self) -> &[u8] {
        &self.metadata
    }

    pub fn archive(&self) -> &[u8] {
        &self.archive
    }
}

fn invalid_input(message: &'static str) -> io::Error {
    io::Error::new(io::ErrorKind::InvalidInput, message)
}

fn validate_lengths(metadata_length: usize, archive_length: usize) -> io::Result<()> {
    if metadata_length == 0 || metadata_length > MAX_METADATA_BYTES {
        return Err(invalid_input("Invalid source metadata length."));
    }

    if archive_length == 0 || archive_length > MAX_COMPRESSED_BYTES {
        return Err(invalid_input("Invalid source archive length."));
    }

    Ok(())
}

/// Writes one complete versioned source frame.
///
/// The caller owns transport deadlines and must close
/// the output stream after writing the frame.
pub fn write_source_input(
    mut writer: impl Write,
    metadata: &[u8],
    archive: &[u8],
) -> io::Result<()> {
    validate_lengths(metadata.len(), archive.len())?;

    writer.write_all(MAGIC)?;

    writer.write_all(&(metadata.len() as u32).to_be_bytes())?;

    writer.write_all(&(archive.len() as u32).to_be_bytes())?;

    writer.write_all(metadata)?;

    writer.write_all(archive)?;

    writer.flush()
}

/// Reads exactly one complete source frame.
///
/// Rejects unsupported versions, oversized lengths,
/// truncated documents and trailing bytes.
///
/// The transport owner must enforce an absolute
/// deadline, including waiting for the final EOF.
pub fn read_source_input(mut reader: impl Read) -> io::Result<SourceProvisioningInput> {
    let mut header = [0_u8; HEADER_BYTES];

    reader.read_exact(&mut header)?;

    if &header[..8] != MAGIC {
        return Err(invalid_input("Unsupported source transfer protocol."));
    }

    let metadata_length = u32::from_be_bytes(
        header[8..12]
            .try_into()
            .expect("Fixed metadata length field"),
    ) as usize;

    let archive_length = u32::from_be_bytes(
        header[12..16]
            .try_into()
            .expect("Fixed archive length field"),
    ) as usize;

    // Validate both lengths before allocating
    // either of the payload buffers.
    validate_lengths(metadata_length, archive_length)?;

    let mut metadata = vec![0_u8; metadata_length];

    let mut archive = vec![0_u8; archive_length];

    reader.read_exact(&mut metadata)?;

    reader.read_exact(&mut archive)?;

    // Exactly one frame is supported.
    //
    // A valid frame must be followed by EOF.
    let mut trailing = [0_u8; 1];

    match reader.read_exact(&mut trailing) {
        Ok(()) => {
            return Err(invalid_input("Unexpected trailing source input."));
        }

        Err(error) if error.kind() == io::ErrorKind::UnexpectedEof => {}

        Err(error) => return Err(error),
    }

    Ok(SourceProvisioningInput { metadata, archive })
}

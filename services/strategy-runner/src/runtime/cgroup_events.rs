//! Phase 6.4F.2A — Bounded cgroup v2 event parsing.
//!
//! This module interprets kernel cgroup.events data.
//! Parsing a document does not establish its origin,
//! ownership, freshness or sandbox identity.
//!
//! A trusted Linux observer must establish those
//! properties before lifecycle quiescence is accepted.

use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;
use std::io::Read;

pub const MAX_CGROUP_EVENTS_BYTES: usize = 4096;

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CgroupEventsError {
    ReadFailed,
    DocumentTooLarge,
    InvalidEncoding,
    InvalidRecord,
    InvalidKey,
    InvalidValue,
    DuplicateKey,
    MissingPopulated,
    MissingFrozen,
    InvalidPopulated,
    InvalidFrozen,
}

impl fmt::Display for CgroupEventsError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Invalid cgroup events evidence: {self:?}")
    }
}

impl Error for CgroupEventsError {}

pub type CgroupEventsResult<T> = Result<T, CgroupEventsError>;

/// Parsed kernel event values.
///
/// These values are not independently authenticated
/// evidence of sandbox quiescence.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct CgroupEvents {
    populated: bool,
    frozen: bool,
}

impl CgroupEvents {
    /// True when this cgroup or its descendants
    /// contain live processes.
    pub fn populated(&self) -> bool {
        self.populated
    }

    /// True when the kernel reports that the
    /// cgroup is frozen.
    pub fn frozen(&self) -> bool {
        self.frozen
    }
}

/// Reads a bounded event document.
///
/// The caller is responsible for opening the
/// correct trusted kernel file.
///
/// This function does not open paths and does
/// not interpret a missing file as an empty cgroup.
pub fn read_cgroup_events<R: Read>(reader: R) -> CgroupEventsResult<CgroupEvents> {
    let mut bytes = Vec::with_capacity(256);

    reader
        .take((MAX_CGROUP_EVENTS_BYTES + 1) as u64)
        .read_to_end(&mut bytes)
        .map_err(|_| CgroupEventsError::ReadFailed)?;

    parse_cgroup_events(&bytes)
}

/// Parses Linux cgroup.events in key-value format.
///
/// Unknown well-formed numeric properties are
/// tolerated for forward compatibility. Duplicate
/// keys are rejected, including unknown keys.
pub fn parse_cgroup_events(bytes: &[u8]) -> CgroupEventsResult<CgroupEvents> {
    if bytes.len() > MAX_CGROUP_EVENTS_BYTES {
        return Err(CgroupEventsError::DocumentTooLarge);
    }

    let document = std::str::from_utf8(bytes).map_err(|_| CgroupEventsError::InvalidEncoding)?;

    // The kernel exposes newline-delimited records.
    // Reject truncated and empty documents.
    let document = document
        .strip_suffix('\n')
        .filter(|document| !document.is_empty())
        .ok_or(CgroupEventsError::InvalidRecord)?;

    let mut values = BTreeMap::new();

    for line in document.split('\n') {
        let (key, value) = line
            .split_once(' ')
            .ok_or(CgroupEventsError::InvalidRecord)?;

        if !valid_key(key) {
            return Err(CgroupEventsError::InvalidKey);
        }

        if !valid_unsigned_integer(value) {
            return Err(CgroupEventsError::InvalidValue);
        }

        let value = value
            .parse::<u64>()
            .map_err(|_| CgroupEventsError::InvalidValue)?;

        if values.insert(key, value).is_some() {
            return Err(CgroupEventsError::DuplicateKey);
        }
    }

    let populated = match values.get("populated") {
        Some(0) => false,
        Some(1) => true,
        Some(_) => {
            return Err(CgroupEventsError::InvalidPopulated);
        }
        None => {
            return Err(CgroupEventsError::MissingPopulated);
        }
    };

    let frozen = match values.get("frozen") {
        Some(0) => false,
        Some(1) => true,
        Some(_) => {
            return Err(CgroupEventsError::InvalidFrozen);
        }
        None => {
            return Err(CgroupEventsError::MissingFrozen);
        }
    };

    Ok(CgroupEvents { populated, frozen })
}

fn valid_key(key: &str) -> bool {
    let bytes = key.as_bytes();

    !bytes.is_empty()
        && bytes.len() <= 64
        && bytes[0].is_ascii_lowercase()
        && bytes
            .iter()
            .all(|byte| byte.is_ascii_lowercase() || byte.is_ascii_digit() || *byte == b'_')
}

fn valid_unsigned_integer(value: &str) -> bool {
    let bytes = value.as_bytes();

    !bytes.is_empty()
        && bytes.len() <= 20
        && bytes.iter().all(u8::is_ascii_digit)
        && (bytes.len() == 1 || bytes[0] != b'0')
}

//! M05 native cgroup v2 resource accounting.
//!
//! Parsing is platform-independent.
//!
//! Parsed counters do not establish kernel origin,
//! directory identity or execution authorization.
//!
//! Native observation must establish those properties
//! before these values are used by a watchdog.

use std::collections::BTreeMap;
use std::error::Error;
use std::fmt;
use std::io::Read;
use std::time::Instant;

pub const MAX_RESOURCE_DOCUMENT_BYTES: usize = 4096;

const MAX_COUNTER_KEY_BYTES: usize = 64;

// --------------------------------------------------
// Errors
// --------------------------------------------------

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum CgroupResourceError {
    ReadFailed,
    DocumentTooLarge,
    InvalidEncoding,
    InvalidRecord,
    InvalidKey,
    InvalidValue,
    DuplicateKey,
    MissingKey(&'static str),
}

impl fmt::Display for CgroupResourceError {
    fn fmt(&self, formatter: &mut fmt::Formatter<'_>) -> fmt::Result {
        write!(formatter, "Invalid cgroup resource evidence: {self:?}")
    }
}

impl Error for CgroupResourceError {}

pub type ResourceResult<T> = Result<T, CgroupResourceError>;

// --------------------------------------------------
// Typed resource counters
// --------------------------------------------------

/// Cumulative CPU accounting.
///
/// Throttling counters can be absent when the
/// CPU controller is not enabled for this cgroup.
///
/// Absence is not equivalent to zero.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct CpuCounters {
    pub usage_usec: u64,
    pub user_usec: u64,
    pub system_usec: u64,
    pub nr_periods: Option<u64>,
    pub nr_throttled: Option<u64>,
    pub throttled_usec: Option<u64>,
}

/// Cumulative memory-controller events.
///
/// A limit event does not by itself establish
/// that the workload was terminated.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct MemoryEvents {
    pub low: u64,
    pub high: u64,
    pub max: u64,
    pub oom: u64,
    pub oom_kill: u64,
    pub oom_group_kill: Option<u64>,
}

/// Cumulative PID-controller events.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct PidEvents {
    pub max: u64,
}

/// Combined resource observations.
///
/// Current memory and task counts are gauges.
/// CPU accounting and event counts are cumulative.
///
/// These fields are collected sequentially and
/// do not constitute an atomic kernel snapshot.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ResourceCounters {
    pub cpu: CpuCounters,
    pub memory_current_bytes: u64,
    pub memory_events: MemoryEvents,
    pub pids_current: u64,
    pub pids_events: PidEvents,
}

/// A resource observation bounded by local
/// monotonic timestamps.
///
/// Consumers must establish that observations
/// refer to the same owned cgroup before comparing
/// their cumulative counters.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct ResourceSnapshot {
    pub observed_from: Instant,
    pub observed_until: Instant,
    pub counters: ResourceCounters,
}

// --------------------------------------------------
// Bounded document reading
// --------------------------------------------------

/// Reads at most the configured maximum plus
/// one byte, allowing oversized input detection.
///
/// The caller must open the trusted kernel file
/// and establish its native filesystem identity.
///
/// The byte limit is not an I/O deadline.
pub fn read_resource_document(reader: impl Read) -> ResourceResult<Vec<u8>> {
    let mut bytes = Vec::with_capacity(256);

    reader
        .take((MAX_RESOURCE_DOCUMENT_BYTES + 1) as u64)
        .read_to_end(&mut bytes)
        .map_err(|_| CgroupResourceError::ReadFailed)?;

    if bytes.len() > MAX_RESOURCE_DOCUMENT_BYTES {
        return Err(CgroupResourceError::DocumentTooLarge);
    }

    Ok(bytes)
}

// --------------------------------------------------
// Strict document grammar
// --------------------------------------------------

fn document_body(bytes: &[u8]) -> ResourceResult<&str> {
    if bytes.len() > MAX_RESOURCE_DOCUMENT_BYTES {
        return Err(CgroupResourceError::DocumentTooLarge);
    }

    let document = std::str::from_utf8(bytes).map_err(|_| CgroupResourceError::InvalidEncoding)?;

    document
        .strip_suffix('\n')
        .filter(|value| !value.is_empty())
        .ok_or(CgroupResourceError::InvalidRecord)
}

fn valid_key(key: &str) -> bool {
    let bytes = key.as_bytes();

    !bytes.is_empty()
        && bytes.len() <= MAX_COUNTER_KEY_BYTES
        && bytes[0].is_ascii_lowercase()
        && bytes.iter().all(|byte| {
            byte.is_ascii_lowercase() || byte.is_ascii_digit() || matches!(byte, b'_' | b'.')
        })
}

fn parse_unsigned(value: &str) -> ResourceResult<u64> {
    let bytes = value.as_bytes();

    if bytes.is_empty()
        || bytes.len() > 20
        || !bytes.iter().all(u8::is_ascii_digit)
        || (bytes.len() > 1 && bytes[0] == b'0')
    {
        return Err(CgroupResourceError::InvalidValue);
    }

    value
        .parse::<u64>()
        .map_err(|_| CgroupResourceError::InvalidValue)
}

/// Parses flat key-value kernel documents.
///
/// Unknown well-formed numeric counters are
/// accepted for forward compatibility.
///
/// Duplicate keys, including unknown keys,
/// are always rejected.
fn parse_flat_counters(bytes: &[u8]) -> ResourceResult<BTreeMap<&str, u64>> {
    let document = document_body(bytes)?;

    let mut values = BTreeMap::new();

    for line in document.split('\n') {
        let (key, value) = line
            .split_once(' ')
            .ok_or(CgroupResourceError::InvalidRecord)?;

        if !valid_key(key) {
            return Err(CgroupResourceError::InvalidKey);
        }

        let value = parse_unsigned(value)?;

        if values.insert(key, value).is_some() {
            return Err(CgroupResourceError::DuplicateKey);
        }
    }

    Ok(values)
}

fn required(values: &BTreeMap<&str, u64>, key: &'static str) -> ResourceResult<u64> {
    values
        .get(key)
        .copied()
        .ok_or(CgroupResourceError::MissingKey(key))
}

// --------------------------------------------------
// Public typed parsers
// --------------------------------------------------

/// Parses cpu.stat.
///
/// Required CPU accounting counters must exist.
/// Optional controller-specific counters retain
/// their absent state.
pub fn parse_cpu_stat(bytes: &[u8]) -> ResourceResult<CpuCounters> {
    let values = parse_flat_counters(bytes)?;

    Ok(CpuCounters {
        usage_usec: required(&values, "usage_usec")?,

        user_usec: required(&values, "user_usec")?,

        system_usec: required(&values, "system_usec")?,

        nr_periods: values.get("nr_periods").copied(),

        nr_throttled: values.get("nr_throttled").copied(),

        throttled_usec: values.get("throttled_usec").copied(),
    })
}

/// Parses memory.events.
///
/// The more recent oom_group_kill counter
/// is optional for kernel compatibility.
pub fn parse_memory_events(bytes: &[u8]) -> ResourceResult<MemoryEvents> {
    let values = parse_flat_counters(bytes)?;

    Ok(MemoryEvents {
        low: required(&values, "low")?,
        high: required(&values, "high")?,
        max: required(&values, "max")?,
        oom: required(&values, "oom")?,
        oom_kill: required(&values, "oom_kill")?,

        oom_group_kill: values.get("oom_group_kill").copied(),
    })
}

/// Parses pids.events.
pub fn parse_pids_events(bytes: &[u8]) -> ResourceResult<PidEvents> {
    let values = parse_flat_counters(bytes)?;

    Ok(PidEvents {
        max: required(&values, "max")?,
    })
}

/// Parses a single unsigned current-value document.
///
/// Suitable for memory.current and pids.current.
///
/// Unlimited-limit strings such as "max" are not
/// valid current-value observations.
pub fn parse_current_value(bytes: &[u8]) -> ResourceResult<u64> {
    parse_unsigned(document_body(bytes)?)
}

/// Effective kernel ceilings. Unlimited controller values are rejected,
/// rather than treated as an ordinary finite limit.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct NativeResourceLimits {
    pub cpu_quota_usec: u64,
    pub cpu_period_usec: u64,
    pub memory_bytes: u64,
    pub swap_bytes: u64,
    pub max_tasks: u64,
}

impl NativeResourceLimits {
    pub fn matches_standard(self) -> bool {
        let expected = super::sandbox_specification::STANDARD_SCRIPT_LIMITS;
        self.cpu_period_usec > 0
            && u128::from(self.cpu_quota_usec) * 1000
                == u128::from(self.cpu_period_usec) * u128::from(expected.cpu_millicores)
            && self.memory_bytes == expected.memory_bytes
            && self.swap_bytes == 0
            && self.max_tasks == u64::from(expected.max_processes)
    }
}

/// Strict finite cpu.max quota/period grammar.
pub fn parse_cpu_max(bytes: &[u8]) -> ResourceResult<(u64, u64)> {
    let body = document_body(bytes)?;
    let (quota, period) = body
        .split_once(' ')
        .ok_or(CgroupResourceError::InvalidRecord)?;
    let quota = parse_unsigned(quota)?;
    let period = parse_unsigned(period)?;
    if quota == 0 || period == 0 {
        return Err(CgroupResourceError::InvalidValue);
    }
    Ok((quota, period))
}

#[cfg(test)]
mod native_limit_tests {
    use super::*;
    #[test]
    fn accepts_only_finite_positive_cpu_ceiling() {
        assert_eq!(parse_cpu_max(b"100000 100000\n").unwrap(), (100000, 100000));
        for invalid in [
            b"max 100000\n".as_slice(),
            b"0 100000\n",
            b"100000 0\n",
            b"100000  100000\n",
            b"100000 100000 1\n",
        ] {
            assert!(parse_cpu_max(invalid).is_err());
        }
    }
    #[test]
    fn compares_exact_standard_limits_without_overflow() {
        let limits = NativeResourceLimits {
            cpu_quota_usec: 400000,
            cpu_period_usec: 100000,
            memory_bytes: 4294967296,
            swap_bytes: 0,
            max_tasks: 32,
        };
        assert!(limits.matches_standard());
        assert!(
            NativeResourceLimits {
                cpu_quota_usec: u64::MAX - 3,
                cpu_period_usec: (u64::MAX - 3) / 4,
                ..limits
            }
            .matches_standard()
        );
        assert!(
            !NativeResourceLimits {
                cpu_quota_usec: 200000,
                ..limits
            }
            .matches_standard()
        );
        assert!(
            !NativeResourceLimits {
                swap_bytes: 1,
                ..limits
            }
            .matches_standard()
        );
        assert!(
            !NativeResourceLimits {
                max_tasks: 33,
                ..limits
            }
            .matches_standard()
        );
        assert!(
            !NativeResourceLimits {
                memory_bytes: limits.memory_bytes + 1,
                ..limits
            }
            .matches_standard()
        );
    }
}

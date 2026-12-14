//! Trusted worker orchestration. This is not the public QEC wire adapter.
//! PostgreSQL and the authenticated coordinator remain authoritative.
#[cfg(target_os = "linux")]
pub mod bridge;
pub mod capacity;
pub mod contracts;
#[cfg(target_os = "linux")]
pub mod journal;
#[cfg(target_os = "linux")]
pub mod native;
#[cfg(target_os = "linux")]
pub mod service;

pub mod lease_guard;
#[cfg(target_os = "linux")]
pub mod maintenance;
pub mod report_batch;

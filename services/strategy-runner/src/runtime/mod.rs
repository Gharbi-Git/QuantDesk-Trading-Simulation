//! Trusted execution runtime infrastructure.
//!
//! Runtime components do not independently authorize
//! users, projects or financial operations.

pub mod attempt_cgroup;
pub mod cgroup_events;
pub mod cgroup_observer;
pub mod cgroup_resources;
pub mod docker_container;
pub mod docker_engine;
pub mod docker_image;
pub mod docker_inspection;
pub mod docker_source;
pub mod docker_start;
pub mod docker_transport;
pub mod execution_watchdog;
pub mod reconciliation;
pub mod reference_gate;
pub mod sandbox_lifecycle;
pub mod sandbox_runtime;
pub mod sandbox_specification;
pub mod sandbox_supervisor;
pub mod script_gate;
pub mod source_archive;
pub mod source_provisioning_input;
pub mod market_datasets;
pub mod unicode_case_folding;
pub mod validated_workspace;
pub mod workspace_manifest;
pub mod workspace_paths;

#[cfg(target_os = "linux")]
pub mod native_execution_watchdog;

#[cfg(target_os = "linux")]
pub mod owned_reference_attempt;

#[cfg(target_os = "linux")]
pub mod owned_reference_supervisor;

#[cfg(target_os = "linux")]
pub mod owned_script_attempt;

#[cfg(target_os = "linux")]
pub mod reference_binding;

#[cfg(target_os = "linux")]
pub mod owned_termination;
#[cfg(target_os = "linux")]
pub mod workspace_materialization;

pub mod execution_output;
#[cfg(target_os = "linux")]
pub mod local_execution_result;
#[cfg(target_os = "linux")]
mod native_output;

pub mod dependency_environment;

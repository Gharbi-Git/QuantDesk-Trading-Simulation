#![forbid(unsafe_code)]

//! QuantDesk Strategy Runner.
//!
//! Provides controlled research execution infrastructure.
//! Public execution orchestration and financial routing
//! are implemented in later milestones.

pub mod runtime;
pub mod worker;

pub fn runner_component_name() -> &'static str {
    "quantdesk-strategy-runner"
}

#[cfg(test)]
mod tests {
    #[test]
    fn bootstrap_name_is_stable() {
        assert_eq!(super::runner_component_name(), "quantdesk-strategy-runner");
    }
}

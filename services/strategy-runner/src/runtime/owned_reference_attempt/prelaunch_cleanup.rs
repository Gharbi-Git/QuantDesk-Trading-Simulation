//! Verified cleanup of a native attempt that never launched.
//!
//! Cancellation and execution deadlines do not establish
//! infrastructure cleanup by themselves.
//!
//! The original container must independently remain in its
//! never-started state, and the original native parent must
//! remain empty and unfrozen.
//!
//! Once launch intent exists, this path is prohibited.

use super::*;

use crate::runtime::sandbox_lifecycle::StopReason;

// ---------------------------------------------------------------------
// Pre-launch classification
// ---------------------------------------------------------------------

fn no_launch_evidence(lifecycle: &SandboxLifecycle) -> bool {
    !lifecycle.launch_requested() && !lifecycle.launch_observed() && lifecycle.exit_code().is_none()
}

fn unstarted_lifecycle(lifecycle: &SandboxLifecycle) -> bool {
    lifecycle.phase() == SandboxPhase::Created
        && no_launch_evidence(lifecycle)
        && lifecycle.quiescence().is_none()
}

fn supported_prelaunch_reason(reason: StopReason) -> bool {
    matches!(
        reason,
        StopReason::UserCancelled | StopReason::DeadlineExceeded
    )
}

/// Classifies only explicit pre-launch stop outcomes.
///
/// Ambiguous transport failures, configuration mismatches,
/// and unexpected runtime observations are deliberately
/// excluded from automatic cleanup admission.
fn classify_prelaunch_error(error: &OwnedAttemptError) -> Option<StopReason> {
    match error {
        OwnedAttemptError::RuntimeBinding(RuntimeBindingError::CancelledBeforeLaunch) => {
            Some(StopReason::UserCancelled)
        }

        OwnedAttemptError::DeadlineExceeded
        | OwnedAttemptError::RuntimeBinding(RuntimeBindingError::DeadlineExceeded)
        | OwnedAttemptError::RuntimeBinding(RuntimeBindingError::Inspection(
            InspectionError::DeadlineExceeded,
        )) => Some(StopReason::DeadlineExceeded),

        _ => None,
    }
}

// ---------------------------------------------------------------------
// Shared removal evidence classification
// ---------------------------------------------------------------------

/// Determines whether retained lifecycle and runtime
/// evidence are compatible with container removal.
///
/// The lifecycle phase is checked separately by the
/// removal operation.
fn removal_evidence_matches(
    lifecycle: &SandboxLifecycle,
    launch_invoked: bool,
    has_runtime_binding: bool,
) -> bool {
    match lifecycle.quiescence() {
        Some(QuiescenceEvidence::NeverStarted) => {
            no_launch_evidence(lifecycle)
                && !has_runtime_binding
                && lifecycle
                    .stop_reason()
                    .is_some_and(supported_prelaunch_reason)
        }

        Some(QuiescenceEvidence::AllProcessesStopped) => {
            launch_invoked
                && lifecycle.launch_requested()
                && lifecycle.launch_observed()
                && lifecycle.exit_code().is_some()
                && has_runtime_binding
        }

        None => false,
    }
}

// ---------------------------------------------------------------------
// Owned attempt extension
// ---------------------------------------------------------------------

impl OwnedReferenceAttempt {
    /// Determines whether an explicit execution error
    /// is eligible for verified pre-launch cleanup.
    ///
    /// This does not establish that the container
    /// actually remained unstarted.
    pub fn prelaunch_cleanup_reason(&self, error: &OwnedAttemptError) -> Option<StopReason> {
        let reason = classify_prelaunch_error(error)?;

        if !self.can_cleanup_unstarted() {
            return None;
        }

        if self
            .lifecycle
            .stop_reason()
            .is_some_and(|existing| existing != reason)
        {
            return None;
        }

        Some(reason)
    }

    fn can_cleanup_unstarted(&self) -> bool {
        self.preparation_requested
            && unstarted_lifecycle(&self.lifecycle)
            && self.creation.is_some()
            && self.parent.is_some()
            && self.runtime_binding.is_none()
    }

    /// Verifies an allocated container that never
    /// launched, then reuses the ordinary removal
    /// and independent finalization mechanisms.
    ///
    /// The cleanup deadline is independent from the
    /// original execution deadline.
    ///
    /// No process exit is fabricated.
    ///
    /// No Docker start or stop operation occurs.
    ///
    /// Any contradictory or uncertain observation
    /// requires reconciliation.
    pub async fn cleanup_unstarted(
        &mut self,
        transport: &DockerTransport,
        request: ReferenceRunRequest<'_>,
        reason: StopReason,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        if !self.can_cleanup_unstarted()
            || !supported_prelaunch_reason(reason)
            || self
                .lifecycle
                .stop_reason()
                .is_some_and(|existing| existing != reason)
        {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        // Preserve the original stop reason and prevent
        // subsequent lifecycle startup.
        self.lifecycle
            .request_stop(reason)
            .map_err(|_| OwnedAttemptError::InvalidLifecycle)?;

        let result = self
            .establish_unstarted_quiescence(transport, request, deadline)
            .await;

        if let Err(error) = result {
            let _ = self.lifecycle.mark_uncertain();

            return Err(error);
        }

        // Reuse the existing one-use removal operation.
        self.request_container_removal(transport, deadline).await?;

        // Reuse the existing independent Docker absence
        // and pinned native parent removal verification.
        self.finalize_removal(transport, deadline).await?;

        Ok(())
    }

    /// Establishes genuine never-started evidence.
    ///
    /// Exclusive trusted infrastructure ownership is
    /// required: no independent actor may start the
    /// retained container concurrently.
    async fn establish_unstarted_quiescence(
        &mut self,
        transport: &DockerTransport,
        request: ReferenceRunRequest<'_>,
        deadline: Instant,
    ) -> OwnedAttemptResult<()> {
        check_deadline(deadline)?;

        if !self.can_cleanup_unstarted() {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        let creation = self
            .creation
            .as_ref()
            .ok_or(OwnedAttemptError::CreationUnavailable)?;

        let parent = self
            .parent
            .as_ref()
            .ok_or(OwnedAttemptError::ParentUnavailable)?;

        if creation.identity().attempt() != self.lifecycle.attempt()
            || self.lifecycle.sandbox() != Some(creation.identity())
            || creation.plan().launch_mode() != ContainerLaunchMode::GatedReference
            || creation.plan().cgroup_plan() != &self.cgroup_plan
            || parent.path() != self.cgroup_plan.kernel_parent()
            || request.specification.attempt() != self.lifecycle.attempt()
            || request.approved_environment.identity() != request.specification.environment()
            || request.approved_environment.image_id() != request.specification.image_id()
            || creation.plan().image_id() != request.specification.image_id()
        {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        let labels = creation.plan().labels();

        for (label, expected) in [
            (
                "io.quantdesk.source.digest",
                request.specification.source_digest(),
            ),
            (
                "io.quantdesk.source.entry-id",
                request.specification.entry_point_file_id(),
            ),
            (
                "io.quantdesk.source.entry-path",
                request.specification.entry_point_path(),
            ),
        ] {
            if labels.get(label).map(String::as_str) != Some(expected) {
                return Err(OwnedAttemptError::InvalidBinding);
            }
        }

        let engine_id = labels
            .get("io.quantdesk.engine")
            .ok_or(OwnedAttemptError::InvalidBinding)?;

        // Reverify the immutable approved runtime image.
        let image = verify_image(
            transport,
            engine_id,
            request.approved_environment,
            request.expected_base_reference,
            deadline,
        )
        .await
        .map_err(|_| OwnedAttemptError::ImageVerificationFailed)?;

        if image.image_id() != creation.plan().image_id() {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        // Require two independent observations of the
        // original container and pinned native parent.
        for observation_index in 0..2 {
            check_deadline(deadline)?;

            let observation = crate::runtime::reference_binding::inspect_process(
                transport, creation, &image, deadline,
            )
            .await?;

            if observation != ProcessObservation::NeverStarted {
                return Err(OwnedAttemptError::TerminalObservationMismatch);
            }

            // An empty parent must also be unfrozen.
            self.require_original_empty_parent()?;

            check_deadline(deadline)?;

            if observation_index == 0 {
                let remaining = deadline.saturating_duration_since(Instant::now());

                let delay = QUIESCENCE_CONFIRMATION_DELAY.min(remaining);

                if delay.is_zero() {
                    return Err(OwnedAttemptError::DeadlineExceeded);
                }

                tokio::time::sleep(delay).await;

                check_deadline(deadline)?;
            }
        }

        // No startup was requested or observed.
        //
        // No artificial ProcessExited transition or
        // synthetic exit code is necessary.
        self.lifecycle
            .observe_quiescence(creation.identity(), QuiescenceEvidence::NeverStarted)
            .map_err(|_| OwnedAttemptError::InvalidLifecycle)?;

        Ok(())
    }

    // -----------------------------------------------------------------
    // Shared removal preconditions
    // -----------------------------------------------------------------

    pub(super) fn has_verified_removal_evidence(&self) -> bool {
        removal_evidence_matches(
            &self.lifecycle,
            self.launch_requested,
            self.runtime_binding.is_some(),
        )
    }

    /// Validates the retained resource associations
    /// for both supported quiescence classifications.
    ///
    /// NeverStarted does not require a runtime binding.
    ///
    /// AllProcessesStopped continues to require the
    /// exact original runtime binding.
    pub(super) fn require_removal_bindings(
        &self,
        creation: &ContainerCreationReceipt,
    ) -> OwnedAttemptResult<()> {
        if !self.has_verified_removal_evidence() {
            return Err(OwnedAttemptError::InvalidLifecycle);
        }

        let parent = self
            .parent
            .as_ref()
            .ok_or(OwnedAttemptError::ParentUnavailable)?;

        if creation.identity().attempt() != self.lifecycle.attempt()
            || self.lifecycle.sandbox() != Some(creation.identity())
            || creation.plan().launch_mode() != ContainerLaunchMode::GatedReference
            || creation.plan().cgroup_plan() != &self.cgroup_plan
            || parent.path() != self.cgroup_plan.kernel_parent()
        {
            return Err(OwnedAttemptError::InvalidBinding);
        }

        match (self.lifecycle.quiescence(), self.runtime_binding.as_ref()) {
            (Some(QuiescenceEvidence::NeverStarted), None) => Ok(()),

            (Some(QuiescenceEvidence::AllProcessesStopped), Some(binding))
                if binding.matches(creation)
                    && binding.parent() == self.cgroup_plan.kernel_parent() =>
            {
                Ok(())
            }

            _ => Err(OwnedAttemptError::InvalidBinding),
        }
    }
}

// ---------------------------------------------------------------------
// Regression tests
// ---------------------------------------------------------------------

#[cfg(test)]
mod tests {
    use super::*;

    use crate::runtime::sandbox_lifecycle::{AttemptIdentity, SandboxIdentity};

    fn created_lifecycle() -> (SandboxLifecycle, SandboxIdentity) {
        let attempt =
            AttemptIdentity::new("execution-001", "attempt-001", "worker-001", 1).unwrap();

        let mut lifecycle = SandboxLifecycle::new(attempt.clone());

        lifecycle.begin_create().unwrap();

        let identity = SandboxIdentity::new(attempt, "runtime-001").unwrap();

        lifecycle.observe_created(identity.clone()).unwrap();

        (lifecycle, identity)
    }

    #[test]
    fn accepts_created_lifecycle_without_launch_intent() {
        let (lifecycle, _) = created_lifecycle();

        assert!(unstarted_lifecycle(&lifecycle));
    }

    #[test]
    fn rejects_prelaunch_cleanup_after_launch_intent() {
        let (mut lifecycle, _) = created_lifecycle();

        lifecycle.begin_start().unwrap();

        assert!(!unstarted_lifecycle(&lifecycle));
    }

    #[test]
    fn rejects_prelaunch_cleanup_during_reconciliation() {
        let (mut lifecycle, _) = created_lifecycle();

        lifecycle.mark_uncertain().unwrap();

        assert!(!unstarted_lifecycle(&lifecycle));
    }

    #[test]
    fn classifies_explicit_prelaunch_cancellation() {
        let error = OwnedAttemptError::RuntimeBinding(RuntimeBindingError::CancelledBeforeLaunch);

        assert_eq!(
            classify_prelaunch_error(&error),
            Some(StopReason::UserCancelled),
        );
    }

    #[test]
    fn classifies_explicit_prelaunch_deadlines() {
        let errors = [
            OwnedAttemptError::DeadlineExceeded,
            OwnedAttemptError::RuntimeBinding(RuntimeBindingError::DeadlineExceeded),
            OwnedAttemptError::RuntimeBinding(RuntimeBindingError::Inspection(
                InspectionError::DeadlineExceeded,
            )),
        ];

        for error in errors {
            assert_eq!(
                classify_prelaunch_error(&error),
                Some(StopReason::DeadlineExceeded,),
            );
        }
    }

    #[test]
    fn rejects_ambiguous_failures_as_prelaunch_cleanup_reasons() {
        let errors = [
            OwnedAttemptError::InvalidBinding,
            OwnedAttemptError::ParentPopulated,
            OwnedAttemptError::EngineVerificationFailed,
            OwnedAttemptError::RuntimeBinding(RuntimeBindingError::TransportFailed),
            OwnedAttemptError::RuntimeBinding(RuntimeBindingError::CancelledBeforeRelease),
            OwnedAttemptError::RuntimeBinding(RuntimeBindingError::GateExitedBeforeRelease(42)),
        ];

        for error in errors {
            assert_eq!(classify_prelaunch_error(&error), None,);
        }
    }

    #[test]
    fn never_started_removal_requires_explicit_stop_reason() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle
            .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
            .unwrap();

        assert!(!removal_evidence_matches(&lifecycle, false, false,));
    }

    #[test]
    fn cancelled_unstarted_container_can_be_removed_without_runtime_binding() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle.request_stop(StopReason::UserCancelled).unwrap();

        lifecycle
            .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
            .unwrap();

        assert!(removal_evidence_matches(&lifecycle, false, false,));

        // The execute_reference method may have been
        // invoked without recording actual launch intent.
        assert!(removal_evidence_matches(&lifecycle, true, false,));

        assert!(lifecycle.exit_code().is_none());

        assert!(!lifecycle.launch_observed());
    }

    #[test]
    fn deadline_before_launch_preserves_never_started_evidence() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle
            .request_stop(StopReason::DeadlineExceeded)
            .unwrap();

        lifecycle
            .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
            .unwrap();

        assert!(removal_evidence_matches(&lifecycle, false, false,));

        lifecycle.begin_remove().unwrap();

        lifecycle.observe_removed(&identity).unwrap();

        assert_eq!(lifecycle.phase(), SandboxPhase::Removed,);

        assert_eq!(lifecycle.stop_reason(), Some(StopReason::DeadlineExceeded,),);

        assert!(lifecycle.exit_code().is_none());
    }

    #[test]
    fn rejects_runtime_binding_for_never_started_evidence() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle.request_stop(StopReason::UserCancelled).unwrap();

        lifecycle
            .observe_quiescence(&identity, QuiescenceEvidence::NeverStarted)
            .unwrap();

        assert!(!removal_evidence_matches(&lifecycle, true, true,));
    }

    #[test]
    fn stopped_execution_still_requires_runtime_binding() {
        let (mut lifecycle, identity) = created_lifecycle();

        lifecycle.begin_start().unwrap();

        lifecycle.observe_started(&identity).unwrap();

        lifecycle.observe_process_exit(&identity, 42).unwrap();

        lifecycle
            .observe_quiescence(&identity, QuiescenceEvidence::AllProcessesStopped)
            .unwrap();

        assert!(removal_evidence_matches(&lifecycle, true, true,));

        assert!(!removal_evidence_matches(&lifecycle, true, false,));

        assert!(!removal_evidence_matches(&lifecycle, false, true,));
    }

    #[test]
    fn removal_requires_verified_quiescence() {
        let (lifecycle, _) = created_lifecycle();

        assert!(!removal_evidence_matches(&lifecycle, false, false,));
    }
}

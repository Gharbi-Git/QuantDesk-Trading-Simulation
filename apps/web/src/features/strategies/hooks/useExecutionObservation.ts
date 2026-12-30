import {
  useEffect,
  useState,
  useSyncExternalStore,
} from 'react'

import {
  researchExecutionApi,
} from '../api/researchExecutionApi'

import {
  createExecutionObserver,
  EMPTY_EXECUTION_OBSERVATION,
  getExecutionObservationIdentity,
} from '../types/executionObservation'

import type {
  ExecutionSubmissionController,
  ExecutionSubmissionState,
} from '../types/executionSubmission'


export function useExecutionObservation(
  submissionController: ExecutionSubmissionController,
  submission: ExecutionSubmissionState,
) {
  const [observer] = useState(
    () => createExecutionObserver(researchExecutionApi),
  )

  const snapshot = useSyncExternalStore(
    observer.subscribe,
    observer.getSnapshot,
    observer.getSnapshot,
  )

  const receipt =
    submission.phase === 'admitted'
    || submission.phase === 'settled'
      ? submission.receipt
      : null

  const recoveredStatus =
    submission.phase === 'recovered'
    || submission.phase === 'recovered-settled'
      ? submission.recoveryTarget.status
      : null

  // Attach to the authoritative execution identity.
  // Recovery must never fabricate an admission receipt.

  useEffect(() => {
    if (receipt) {
      observer.observe(receipt)
    } else if (recoveredStatus) {
      observer.observeRecovered(recoveredStatus)
    } else {
      observer.clear()
    }

    return observer.pause
  }, [
    observer,
    receipt,
    recoveredStatus,
  ])

  const identity =
    receipt ?? recoveredStatus

  const observed =
    getExecutionObservationIdentity(snapshot)

  // Evidence is visible only for the matching execution
  // identity, submission timestamp and provenance.

  const state =
    identity
    && observed
    && observed.executionId.toLowerCase()
      === identity.executionId.toLowerCase()
    && observed.submittedAt === identity.submittedAt
    && Boolean(snapshot.receipt) === Boolean(receipt)
      ? snapshot
      : EMPTY_EXECUTION_OBSERVATION

  // Both newly admitted and recovered executions require
  // confirmed terminal status and final event evidence.

  useEffect(() => {
    if (
      state.phase === 'settled'
      && state.status
    ) {
      submissionController.settle(state.status)
    }
  }, [
    submissionController,
    state,
  ])

  return {
    state,
    retry: observer.retry,
  }
}
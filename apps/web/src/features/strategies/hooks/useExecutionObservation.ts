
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

  // Attach observation only after receiving
  // the authoritative admission identity.

  useEffect(() => {
    if (receipt) {
      observer.observe(receipt)
    } else {
      observer.clear()
    }

    return observer.pause
  }, [observer, receipt])

  // Hide previous-run evidence immediately
  // when a new submission intent begins.

  const state =
    receipt
    && snapshot.receipt?.executionId === receipt.executionId
      ? snapshot
      : EMPTY_EXECUTION_OBSERVATION

  // The observer must confirm status and final events
  // before releasing the submission controller.

  useEffect(() => {
    if (
      state.phase === 'settled'
      && state.status
    ) {
      submissionController.settle(state.status)
    }
  }, [submissionController, state])

  return {
    state,
    retry: observer.retry,
  }
}

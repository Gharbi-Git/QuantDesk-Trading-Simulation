import {
  useEffect,
  useMemo,
  useSyncExternalStore,
} from 'react'

import {
  researchExecutionApi,
} from '../api/researchExecutionApi'

import {
  createExecutionRecoveryCoordinator,
} from '../types/executionRecoveryCoordinator'

import type {
  ExecutionSubmissionController,
} from '../types/executionSubmission'


export function useExecutionRecovery(
  projectId: string | null,
  submissionController: ExecutionSubmissionController,
) {
  const coordinator = useMemo(
    () => createExecutionRecoveryCoordinator(
      submissionController,
      researchExecutionApi,
    ),
    [submissionController],
  )

  const snapshot = useSyncExternalStore(
    coordinator.subscribe,
    coordinator.getSnapshot,
    coordinator.getSnapshot,
  )

  useEffect(
    () => coordinator.activate(projectId),
    [
      coordinator,
      projectId,
    ],
  )

  const state =
    snapshot.phase !== 'idle'
    && snapshot.projectId !== projectId
      ? { phase: 'idle' as const }
      : snapshot

  return {
    state,
    refresh: coordinator.refresh,
    select: coordinator.select,
    getRunBlockReason: coordinator.getRunBlockReason,
  }
}
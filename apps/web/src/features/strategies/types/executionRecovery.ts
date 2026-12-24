import {
  isTerminalExecutionState,
  MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS,
} from '../api/researchExecutionContracts'

import type {
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import {
  MAX_EXECUTION_HISTORY_LIMIT,
} from './executionHistory'

import type {
  ExecutionHistoryEntry,
  ExecutionHistoryState,
} from './executionHistory'


export const EXECUTION_RECOVERY_HISTORY_LIMIT =
  MAX_EXECUTION_HISTORY_LIMIT


export type ExecutionRecoveryTarget = {
  readonly projectId: string
  readonly revisionId: string
  readonly entryPointFileId: string
  readonly entryPointPath: string
  readonly status: ExecutionStatus
}


export type ExecutionRecoveryCoverage =
  | 'not-truncated'
  | 'possibly-truncated'


export type ExecutionRecoveryState =
  | {
      phase: 'idle'
    }
  | {
      phase: 'checking'
      projectId: string
    }
  | {
      phase: 'unavailable'
      projectId: string
      reason: 'timeout' | 'transport'
    }
  | {
      phase: 'ready'
      projectId: string
      coverage: ExecutionRecoveryCoverage
      candidates: readonly ExecutionRecoveryTarget[]
      suggestedExecutionId: string | null
    }


export function createExecutionRecoveryTarget(
  projectId: string,
  entry: ExecutionHistoryEntry,
): ExecutionRecoveryTarget | null {
  if (isTerminalExecutionState(entry.status.state)) {
    return null
  }

  return {
    projectId,
    revisionId: entry.revisionId,
    entryPointFileId: entry.entryPointFileId,
    entryPointPath: entry.entryPointPath,
    status: {
      ...entry.status,
    },
  }
}


export function deriveExecutionRecoveryState(
  projectId: string | null,
  history: ExecutionHistoryState,
): ExecutionRecoveryState {
  if (projectId === null) {
    return {
      phase: 'idle',
    }
  }

  if (
    history.phase === 'idle'
    || history.projectId !== projectId
    || history.limit !== EXECUTION_RECOVERY_HISTORY_LIMIT
  ) {
    return {
      phase: 'checking',
      projectId,
    }
  }

  if (history.phase === 'loading') {
    return {
      phase: 'checking',
      projectId,
    }
  }

  if (history.phase === 'error') {
    return {
      phase: 'unavailable',
      projectId,
      reason: history.reason,
    }
  }

  const candidates: ExecutionRecoveryTarget[] = []

  for (const entry of history.entries) {
    const target = createExecutionRecoveryTarget(
      projectId,
      entry,
    )

    if (target !== null) {
      candidates.push(target)
    }
  }

  const coverage: ExecutionRecoveryCoverage =
    history.entries.length >= history.limit
      ? 'possibly-truncated'
      : 'not-truncated'

  const suggestedExecutionId =
    coverage === 'not-truncated'
    && candidates.length === 1
      ? candidates[0].status.executionId
      : null

  return {
    phase: 'ready',
    projectId,
    coverage,
    candidates,
    suggestedExecutionId,
  }
}
export function deriveActiveExecutionRecoveryState(
  projectId: string | null,
  discovery: ExecutionHistoryState,
): ExecutionRecoveryState {
  if (projectId === null) {
    return { phase: 'idle' }
  }

  if (
    discovery.phase === 'idle'
    || discovery.projectId !== projectId
    || discovery.limit !== MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS
    || discovery.phase === 'loading'
  ) {
    return { phase: 'checking', projectId }
  }

  if (discovery.phase === 'error') {
    return {
      phase: 'unavailable',
      projectId,
      reason: discovery.reason,
    }
  }

  const candidates: ExecutionRecoveryTarget[] = []
  const seen = new Set<string>()

  for (const entry of discovery.entries) {
    const target = createExecutionRecoveryTarget(projectId, entry)
    const identity = entry.status.executionId.toLowerCase()

    if (
      target === null
      || seen.has(identity)
      || candidates.length >= MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS
    ) {
      return {
        phase: 'unavailable',
        projectId,
        reason: 'transport',
      }
    }

    seen.add(identity)
    candidates.push(target)
  }

  // The backend fails rather than returning an incomplete active set.
  // Exactly 200 entries is therefore a complete successful response.
  return {
    phase: 'ready',
    projectId,
    coverage: 'not-truncated',
    candidates,
    suggestedExecutionId: candidates.length === 1
      ? candidates[0].status.executionId
      : null,
  }
}


export function findExecutionRecoveryTarget(
  recovery: ExecutionRecoveryState,
  projectId: string,
  executionId: string | null,
): ExecutionRecoveryTarget | null {
  if (
    recovery.phase !== 'ready'
    || recovery.projectId !== projectId
    || executionId === null
  ) {
    return null
  }

  return recovery.candidates.find(
    candidate =>
      candidate.status.executionId === executionId,
  ) ?? null
}


export function getSuggestedExecutionRecoveryTarget(
  recovery: ExecutionRecoveryState,
  projectId: string,
): ExecutionRecoveryTarget | null {
  if (
    recovery.phase !== 'ready'
    || recovery.coverage !== 'not-truncated'
    || recovery.candidates.length !== 1
  ) {
    return null
  }

  return findExecutionRecoveryTarget(
    recovery,
    projectId,
    recovery.suggestedExecutionId,
  )
}


export function hasOutstandingExecutionCandidates(
  recovery: ExecutionRecoveryState,
): boolean {
  return (
    recovery.phase === 'ready'
    && recovery.candidates.length > 0
  )
}


export function describeExecutionRecovery(
  recovery: ExecutionRecoveryState,
): string | null {
  switch (recovery.phase) {
    case 'idle':
      return null

    case 'checking':
      return 'Checking the server for outstanding executions.'

    case 'unavailable':
      return recovery.reason === 'timeout'
        ? 'Execution recovery timed out. Retry the server lookup.'
        : 'Execution recovery is unavailable. Retry the server lookup.'

    case 'ready': {
      const count = recovery.candidates.length

      if (recovery.coverage === 'possibly-truncated') {
        const prefix = count === 0
          ? 'No outstanding executions were found in the returned history.'
          : `${count} outstanding execution${count === 1 ? '' : 's'} found.`

        return (
          prefix
          + ' Older executions may exist outside the returned history.'
        )
      }

      if (count === 0) {
        return null
      }

      if (count === 1) {
        return 'An outstanding execution is available for recovery.'
      }

      return (
        `${count} outstanding executions are available. `
        + 'Select an execution to recover.'
      )
    }
  }
}
import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import {
  createExecutionHistoryController,
} from './executionHistory'
import {
  MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS,
} from '../api/researchExecutionContracts'

import {
  deriveActiveExecutionRecoveryState,
  findExecutionRecoveryTarget,
  getSuggestedExecutionRecoveryTarget,
} from './executionRecovery'

import type {
  ExecutionRecoveryState,
} from './executionRecovery'

import {
  executionSubmissionBlockReason,
} from './executionSubmission'

import type {
  ExecutionSubmissionController,
  ExecutionSubmissionState,
} from './executionSubmission'


function discoveryScope(
  submission: ExecutionSubmissionState,
): string | null {
  if (
    executionSubmissionBlockReason(submission)
    !== null
  ) {
    return null
  }

  if (
    submission.phase === 'settled'
    || submission.phase === 'recovered-settled'
  ) {
    return submission.phase
      + ':'
      + submission.status.executionId
  }

  return submission.phase
}


export function createExecutionRecoveryCoordinator(
  submission: ExecutionSubmissionController,
  api: Pick<ResearchExecutionApiClient, 'listActiveProjectExecutions'>,
) {
  // Reuse the abortable request controller, not the history endpoint.
  const history = createExecutionHistoryController({
    listProjectExecutions: (project, _query, signal) =>
      api.listActiveProjectExecutions(project, signal),
  })

  let projectId: string | null = null
  let scope: string | null = null

  let state: ExecutionRecoveryState = {
    phase: 'idle',
  }

  let generation = 0

  let unsubscribeHistory:
    (() => void) | null = null

  let unsubscribeSubmission:
    (() => void) | null = null

  const listeners = new Set<() => void>()


  function getSnapshot() {
    return state
  }


  function subscribe(listener: () => void) {
    listeners.add(listener)

    return () => {
      listeners.delete(listener)
    }
  }


  function publish(next: ExecutionRecoveryState) {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }


  function canDiscover(): boolean {
    return (
      projectId !== null
      && scope !== null
      && scope === discoveryScope(
        submission.getSnapshot(),
      )
    )
  }


  function select(executionId: string): boolean {
    if (!canDiscover() || projectId === null) {
      return false
    }

    const target = findExecutionRecoveryTarget(
      state,
      projectId,
      executionId,
    )

    return (
      target !== null
      && submission.recover(target)
    )
  }


  function updateFromHistory(): void {
    const discoveryProject =
      canDiscover() ? projectId : null

    publish(
            deriveActiveExecutionRecoveryState(
        discoveryProject,
        history.getSnapshot(),
      ),
    )

    // Automatic attachment is allowed only for a single
    // candidate from a non-truncated initial lookup.
    //
    // Never replace a verified result or unresolved
    // local admission automatically.

    if (
      discoveryProject !== null
      && submission.getSnapshot().phase === 'idle'
    ) {
      const suggestion =
        getSuggestedExecutionRecoveryTarget(
          state,
          discoveryProject,
        )

      if (suggestion) {
        select(suggestion.status.executionId)
      }
    }
  }


  function synchronize(): void {
        // Automatically attach only a single candidate from a
    // complete active lookup. Never replace a result
    // or an unresolved local admission.
    const nextScope =
      projectId === null
        ? null
        : discoveryScope(
            submission.getSnapshot(),
          )

    if (scope === nextScope) {
      return
    }

    scope = nextScope

    history.clear()

    updateFromHistory()

    if (
      projectId !== null
      && scope !== null
    ) {
      void history.load(
        projectId,
        MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS,
      )
    }
  }


  function deactivate(): void {
    generation++

    unsubscribeHistory?.()
    unsubscribeSubmission?.()

    unsubscribeHistory = null
    unsubscribeSubmission = null

    projectId = null
    scope = null

    history.clear()

    if (state.phase !== 'idle') {
      publish({
        phase: 'idle',
      })
    }
  }


  function activate(
    nextProjectId: string | null,
  ): () => void {
    deactivate()

    const token = generation

    projectId = nextProjectId

    if (projectId !== null) {
      unsubscribeHistory =
        history.subscribe(updateFromHistory)

      unsubscribeSubmission =
        submission.subscribe(synchronize)

      synchronize()
    }

    return () => {
      if (generation === token) {
        deactivate()
      }
    }
  }


  function refresh(): Promise<boolean> {
        // Automatically attach only a single candidate from a
    // complete active lookup. Never replace a result
    // or an unresolved local admission.
    if (
      !canDiscover()
      || projectId === null
    ) {
      return Promise.resolve(false)
    }

    return history.load(
      projectId,
      MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS,
    )
  }


  function getRunBlockReason(
    expectedProjectId: string | null,
  ): string | null {
    if (expectedProjectId === null) {
      return null
    }

    const admissionBlock =
      executionSubmissionBlockReason(
        submission.getSnapshot(),
      )

    if (admissionBlock !== null) {
      return admissionBlock
    }

    if (
      projectId !== expectedProjectId
      || !canDiscover()
      || state.phase === 'idle'
      || state.projectId !== expectedProjectId
      || state.phase === 'checking'
    ) {
      return 'Checking the server for outstanding executions.'
    }

    if (state.phase === 'unavailable') {
      return 'Execution recovery is unavailable. Retry discovery before running.'
    }

    if (state.candidates.length > 0) {
      return 'Recover an outstanding execution before starting a new run.'
    }

    if (state.coverage === 'possibly-truncated') {
      return 'Execution history is incomplete. Outstanding executions cannot be excluded.'
    }

    return null
  }


  return {
    getSnapshot,
    subscribe,
    activate,
    refresh,
    select,
    getRunBlockReason,
  }
}
import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import type {
  ExecutionStatus,
} from '../api/researchExecutionContracts'

export type ExecutionCancellationTarget = {
  executionId: ExecutionStatus['executionId']
  status: ExecutionStatus | null
}

type CancellationFailure =
  | 'transport'
  | 'timeout'
  | 'inconsistent-response'

export type ExecutionCancellationState =
  | {
      phase: 'idle'
    }
  | {
      phase: 'requesting'
      executionId: ExecutionStatus['executionId']
    }
  | {
      phase: 'acknowledged'
      executionId: ExecutionStatus['executionId']
      status: ExecutionStatus
    }
  | {
      phase: 'uncertain'
      executionId: ExecutionStatus['executionId']
      failure: CancellationFailure
    }

export const EXECUTION_CANCELLATION_TIMEOUT_MS = 15_000

function isCancellableState(
  state: ExecutionStatus['state'],
): boolean {
  return (
    state === 'QUEUED' ||
    state === 'PREPARING' ||
    state === 'RUNNING'
  )
}

// ============================================================
// 1. Cancellation eligibility
// ============================================================

export function executionCancellationBlockReason(
  target: ExecutionCancellationTarget | null,
  cancellation: ExecutionCancellationState,
): string | null {
  if (!target) {
    return 'No admitted execution to stop'
  }

  if (
    target.status &&
    target.status.executionId !== target.executionId
  ) {
    return 'Execution status identity does not match'
  }

  if (
    target.status &&
    (
      !isCancellableState(target.status.state) ||
      target.status.stopReason !== undefined
    )
  ) {
    return (
      'Execution cannot be stopped in state ' +
      target.status.state
    )
  }

  if (
    cancellation.phase !== 'idle' &&
    cancellation.executionId === target.executionId
  ) {
    if (cancellation.phase === 'requesting') {
      return 'Cancellation request in progress'
    }

    if (cancellation.phase === 'acknowledged') {
      return (
        'Cancellation response received; awaiting observation'
      )
    }
  }

  return null
}

// ============================================================
// 2. Cancellation response consistency
// ============================================================

function isConsistentResponse(
  target: ExecutionCancellationTarget,
  response: ExecutionStatus,
): boolean {
  if (
    response.executionId !== target.executionId ||
    isCancellableState(response.state)
  ) {
    return false
  }

  if (
    target.status &&
    (
      response.stateRevision <= target.status.stateRevision ||
      response.latestEventSequence <
        target.status.latestEventSequence
    )
  ) {
    return false
  }

  return true
}

// ============================================================
// 3. Cancellation presentation
// ============================================================

export function describeExecutionCancellation(
  cancellation: ExecutionCancellationState,
  executionId: ExecutionStatus['executionId'] | null,
  observedStatus: ExecutionStatus | null,
): string | null {
  if (
    cancellation.phase === 'idle' ||
    cancellation.executionId !== executionId
  ) {
    return null
  }

  const observed =
    observedStatus?.executionId === executionId
      ? observedStatus
      : null

  switch (cancellation.phase) {
    case 'requesting':
      return (
        'Sending cancellation request. ' +
        'Execution observation remains independent.'
      )

    case 'acknowledged': {
      const response = cancellation.status

      const latest =
        observed &&
        observed.stateRevision >= response.stateRevision
          ? ' Latest observed state: ' + observed.state + '.'
          : ''

      return (
        'Cancellation endpoint returned ' +
        response.state +
        (
          response.stopReason
            ? ' (' + response.stopReason + ').'
            : '.'
        ) +
        latest +
        ' Execution completion is verified by observation.'
      )
    }

    case 'uncertain': {
      const reason =
        cancellation.failure === 'timeout'
          ? 'Request timed out.'
          : cancellation.failure === 'inconsistent-response'
            ? 'Cancellation response was inconsistent.'
            : 'Request failed or its response was unavailable.'

      if (
        observed &&
        (
          !isCancellableState(observed.state) ||
          observed.stopReason !== undefined
        )
      ) {
        return (
          'Cancellation response not confirmed. ' +
          reason +
          ' Latest observed state: ' +
          observed.state +
          '. No additional Stop request is available.'
        )
      }

      return (
        'Cancellation response not confirmed. ' +
        reason +
        ' Use Stop to retry for the same execution. ' +
        'Observation remains independent.'
      )
    }
  }
}

// ============================================================
// 4. Cancellation request controller
// ============================================================

export function createExecutionCancellationController(
  api: Pick<ResearchExecutionApiClient, 'cancelExecution'>,
  timeoutMs = EXECUTION_CANCELLATION_TIMEOUT_MS,
) {
  if (
    !Number.isSafeInteger(timeoutMs) ||
    timeoutMs <= 0
  ) {
    throw new RangeError(
      'Invalid cancellation request timeout',
    )
  }

  let state: ExecutionCancellationState = {
    phase: 'idle',
  }

  let generation = 0

  const listeners = new Set<() => void>()

  function getSnapshot(): ExecutionCancellationState {
    return state
  }

  function subscribe(
    listener: () => void,
  ): () => void {
    listeners.add(listener)

    return () => {
      listeners.delete(listener)
    }
  }

  function publish(
    next: ExecutionCancellationState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  async function request(
    target: ExecutionCancellationTarget | null,
  ): Promise<boolean> {
    if (
      !target ||
      executionCancellationBlockReason(
        target,
        state,
      ) !== null
    ) {
      return false
    }

    const executionId = target.executionId

    const requestGeneration = ++generation

    publish({
      phase: 'requesting',
      executionId,
    })

    const abort = new AbortController()

    let timedOut = false

    let timer:
      ReturnType<typeof setTimeout> | undefined

    const timeout = new Promise<never>((_, reject) => {
      timer = setTimeout(() => {
        timedOut = true

        abort.abort()

        reject(
          new Error(
            'Cancellation request timed out',
          ),
        )
      }, timeoutMs)
    })

    try {
      const response = await Promise.race([
        api.cancelExecution(
          executionId,
          abort.signal,
        ),
        timeout,
      ])

      if (requestGeneration !== generation) {
        return false
      }

      if (!isConsistentResponse(target, response)) {
        publish({
          phase: 'uncertain',
          executionId,
          failure: 'inconsistent-response',
        })

        return false
      }

      publish({
        phase: 'acknowledged',
        executionId,
        status: response,
      })

      return true
    } catch {
      if (requestGeneration !== generation) {
        return false
      }

      publish({
        phase: 'uncertain',
        executionId,
        failure: timedOut ? 'timeout' : 'transport',
      })

      return false
    } finally {
      if (timer !== undefined) {
        clearTimeout(timer)
      }
    }
  }

  return {
    getSnapshot,
    subscribe,
    request,
  }
}
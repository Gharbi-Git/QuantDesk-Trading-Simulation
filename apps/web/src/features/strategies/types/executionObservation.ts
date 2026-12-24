
import {
  isTerminalExecutionState,
} from '../api/researchExecutionContracts'

import type {
  ExecutionReceipt,
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import type {
  ExecutionEvent,
  ExecutionEventPage,
} from '../api/researchExecutionEvidence'

export type ExecutionObservationApi = Pick<
  ResearchExecutionApiClient,
  'getExecutionStatus' | 'getExecutionEvents'
>

export type ExecutionObservationPhase =
  | 'idle'
  | 'observing'
  | 'retrying'
  | 'paused'
  | 'settled'

export interface ExecutionObservationState {
  readonly phase: ExecutionObservationPhase
  readonly receipt: ExecutionReceipt | null
  readonly recoveredFrom: ExecutionStatus | null
  readonly status: ExecutionStatus | null
  readonly events: readonly ExecutionEvent[]
  readonly afterSequence: number
  readonly latestSequence: number
  readonly bufferedBytes: number
  readonly consecutiveFailures: number
  readonly error: string | null
}

const PAGE_LIMIT = 16
const POLL_MS = 1000
const TIMEOUT_MS = 15000
const MAX_RETRIES = 3
const MAX_EVENTS = 8192
const MAX_BYTES = 8 * 1024 * 1024

const encoder = new TextEncoder()

export const EMPTY_EXECUTION_OBSERVATION:
  ExecutionObservationState = Object.freeze({
    phase: 'idle',
    receipt: null,
    recoveredFrom: null,
    status: null,
    events: Object.freeze([]),
    afterSequence: 0,
    latestSequence: 0,
    bufferedBytes: 0,
    consecutiveFailures: 0,
    error: null,
  })
  export function getExecutionObservationIdentity(
  state: ExecutionObservationState,
): Pick<
  ExecutionReceipt,
  'executionId' | 'submittedAt'
> | null {
  return state.receipt ?? state.recoveredFrom
}

// ============================================================
// 1. Cross-response consistency
// ============================================================

function requireObservation(
  condition: unknown,
  message: string,
): asserts condition {
  if (!condition) {
    throw new Error(message)
  }
}

function sameId(
  a: string | undefined,
  b: string | undefined,
): boolean {
  return (
    a !== undefined
    && b !== undefined
    && a.toLowerCase() === b.toLowerCase()
  )
}

function checkStatus(
  previous: ExecutionObservationState,
  next: ExecutionStatus,
): void {
   const identity =
    getExecutionObservationIdentity(previous)

  requireObservation(
    identity
    && sameId(
      identity.executionId,
      next.executionId,
    )
    && identity.submittedAt === next.submittedAt,
    'Status identity mismatch.',
  )

  requireObservation(
    next.latestEventSequence >= previous.latestSequence,
    'Server event watermark regressed.',
  )

  const old = previous.status

  if (!old) return

  requireObservation(
    next.stateRevision >= old.stateRevision,
    'Server state revision regressed.',
  )

  if (next.stateRevision === old.stateRevision) {
    requireObservation(
      next.state === old.state
      && next.stateChangedAt === old.stateChangedAt,
      'Conflicting status at the same revision.',
    )
  }

  if (isTerminalExecutionState(old.state)) {
    requireObservation(
      next.state === old.state
      && next.stateRevision === old.stateRevision
      && sameId(next.resultId, old.resultId)
      && next.completedAt === old.completedAt
      && next.latestEventSequence === old.latestEventSequence,
      'Terminal status changed.',
    )
  }
}

// ============================================================
// 2. Ordered event accumulation
// ============================================================

function appendPage(
  previous: ExecutionObservationState,
  page: ExecutionEventPage,
): ExecutionObservationState {
   const identity =
    getExecutionObservationIdentity(previous)

  requireObservation(
    identity
    && sameId(
      page.executionId,
      identity.executionId,
    ),
    'Event page identity mismatch.',
  )
  requireObservation(
    page.earliestAvailableSequence === 1
    && page.latestSequence >= previous.latestSequence,
    'Event history is missing or regressed.',
  )

  requireObservation(
    page.events.length <= PAGE_LIMIT
    && page.nextAfterSequence
      === previous.afterSequence + page.events.length
    && page.nextAfterSequence <= page.latestSequence
    && page.hasMore
      === (page.nextAfterSequence < page.latestSequence)
    && (page.events.length > 0 || !page.hasMore),
    'Invalid replay cursor.',
  )

  if (
    previous.status
    && isTerminalExecutionState(previous.status.state)
  ) {
    requireObservation(
      page.latestSequence === previous.status.latestEventSequence,
      'Event watermark differs from terminal status.',
    )
  }

  let last = previous.events.at(-1)

  for (let i = 0; i < page.events.length; i++) {
    const event = page.events[i]

    requireObservation(
      sameId(event.executionId, page.executionId)
      && event.eventSequence
        === previous.afterSequence + i + 1,
      'Non-contiguous execution events.',
    )

    requireObservation(
      last?.type !== 'EXECUTION_COMPLETED',
      'Events appeared after completion.',
    )

    if (last?.type === 'RESULT_AVAILABLE') {
      requireObservation(
        event.type === 'EXECUTION_COMPLETED'
        && sameId(
          event.payload.resultId,
          last.payload.resultId,
        ),
        'Result event mismatch.',
      )
    }

    if (event.type === 'EXECUTION_COMPLETED') {
      requireObservation(
        last?.type === 'RESULT_AVAILABLE'
        && event.eventSequence === page.latestSequence
        && !page.hasMore,
        'Completion is not the final event.',
      )
    }

    last = event
  }

  const bytes =
    previous.bufferedBytes
    + encoder.encode(JSON.stringify(page.events)).byteLength

  requireObservation(
    previous.events.length + page.events.length <= MAX_EVENTS
    && bytes <= MAX_BYTES,
    'Local observation buffer limit exceeded. Event history remains on the server.',
  )

  return {
    ...previous,
    events: [...previous.events, ...page.events],
    afterSequence: page.nextAfterSequence,
    latestSequence: page.latestSequence,
    bufferedBytes: bytes,
  }
}

// ============================================================
// 3. Authoritative terminal settlement
// ============================================================

function isSettled(
  state: ExecutionObservationState,
): boolean {
  const status = state.status

  if (
    !status
    || !isTerminalExecutionState(status.state)
    || state.afterSequence < status.latestEventSequence
  ) {
    return false
  }

  const completed = state.events.at(-1)

  const result = state.events.at(-2)

  requireObservation(
    state.afterSequence === status.latestEventSequence
    && completed?.type === 'EXECUTION_COMPLETED'
    && result?.type === 'RESULT_AVAILABLE'
    && completed.payload.state === status.state
    && completed.payload.stateRevision === status.stateRevision
    && sameId(completed.payload.resultId, status.resultId)
    && sameId(result.payload.resultId, status.resultId)
    && completed.payload.completedAt === status.completedAt,
    'Terminal status and completion evidence disagree.',
  )

  return true
}

// ============================================================
// 4. Observation presentation
// ============================================================

export function describeExecutionObservation(
  state: ExecutionObservationState,
): string {
  const identity =
    getExecutionObservationIdentity(state)

  if (!identity) {
    return ''
  }

  const summary = state.status
    ? `Execution ${identity.executionId}: ${state.status.state}. `
      + `State revision ${state.status.stateRevision}. `
      + `Events ${state.afterSequence}/${state.latestSequence}.`
    : `Execution ${identity.executionId}: awaiting authoritative status.`

  if (state.phase === 'settled') {
    return summary + ' Terminal evidence confirmed.'
  }

  if (
    state.phase === 'paused'
    || state.phase === 'retrying'
  ) {
    return summary
      + ' Observation interrupted; last known state only. '
      + (state.error ?? '')
  }

  if (
    state.status
    && isTerminalExecutionState(state.status.state)
  ) {
    return summary + ' Checking final event evidence.'
  }

  return summary
}

// ============================================================
// 5. Sequential observation controller
// ============================================================

export function createExecutionObserver(
  api: ExecutionObservationApi,
) {
  let state = EMPTY_EXECUTION_OBSERVATION

  const listeners = new Set<() => void>()

  let generation = 0

  let active = false

  let timer:
    | ReturnType<typeof setTimeout>
    | undefined

  let request:
    | AbortController
    | undefined

  const getSnapshot = () => state

  function subscribe(
    listener: () => void,
  ): () => void {
    listeners.add(listener)

    return () => {
      listeners.delete(listener)
    }
  }

  function publish(
    next: ExecutionObservationState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  function pause(): void {
    generation++

    active = false

    if (timer !== undefined) {
      clearTimeout(timer)
    }

    timer = undefined

    request?.abort()
    request = undefined
  }

  function clear(): void {
    pause()

    if (state !== EMPTY_EXECUTION_OBSERVATION) {
      publish(EMPTY_EXECUTION_OBSERVATION)
    }
  }

  const current = (token: number) =>
    active && generation === token

  function schedule(
    token: number,
    delay: number,
  ): void {
    if (!current(token)) return

    timer = setTimeout(() => {
      timer = undefined

      void poll(token)
    }, delay)
  }

  // ----------------------------------------------------------
  // Retrieve status, then at most one ordered event page.
  // Schedule the next cycle only after the current cycle ends.
  // ----------------------------------------------------------
async function poll(
  token: number,
): Promise<void> {
  const identity =
    getExecutionObservationIdentity(state)

  if (!current(token) || !identity) {
    return
  }

  const id = identity.executionId

    const controller = new AbortController()

    request = controller

    const timeout = setTimeout(
      () => controller.abort(),
      TIMEOUT_MS,
    )

    let delay = POLL_MS

    try {
      const status = await api.getExecutionStatus(
        id,
        controller.signal,
      )

      if (!current(token)) return

      controller.signal.throwIfAborted()

      checkStatus(state, status)

      // Keep the newest authoritative status even
      // if subsequent event collection fails.

      publish({
        ...state,
        status,
        latestSequence: status.latestEventSequence,
      })

      if (!current(token)) return

      let next = state

      if (
        next.afterSequence < status.latestEventSequence
      ) {
        const page = await api.getExecutionEvents(
          id,
          {
            afterSequence: next.afterSequence,
            limit: PAGE_LIMIT,
          },
          controller.signal,
        )

        if (!current(token)) return

        controller.signal.throwIfAborted()

        next = appendPage(state, page)
      }

      const settled = isSettled(next)

      publish({
        ...next,
        phase: settled ? 'settled' : 'observing',
        error: null,
        consecutiveFailures: 0,
      })

      if (!current(token)) return

      if (settled) {
        active = false

        return
      }

      // Drain remaining pages without waiting
      // for the normal polling interval.

      if (next.afterSequence < next.latestSequence) {
        delay = 0
      }
    } catch (error) {
      if (!current(token)) return

      const failures =
        state.consecutiveFailures + 1

      const message = controller.signal.aborted
        ? 'Observation request timed out.'
        : error instanceof Error
          ? error.message
          : 'Execution observation failed.'

      const httpStatus =
        typeof error === 'object'
        && error !== null
        && 'status' in error
          ? error.status
          : undefined

      const paused =
        failures > MAX_RETRIES
        || httpStatus === 401
        || httpStatus === 403
        || httpStatus === 404

      publish({
        ...state,
        phase: paused ? 'paused' : 'retrying',
        consecutiveFailures: failures,
        error: message,
      })

      if (!current(token)) return

      if (paused) {
        active = false

        return
      }

      delay = POLL_MS * 2 ** (failures - 1)
    } finally {
      clearTimeout(timeout)

      if (request === controller) {
        request = undefined
      }
    }

    schedule(token, delay)
  }

  // ----------------------------------------------------------
  // Start or resume the selected execution.
  // ----------------------------------------------------------

  function resume(): void {
    if (
      active
      || !getExecutionObservationIdentity(state)
      || state.phase === 'settled'
    ) {
      return
    }

    active = true

    const token = ++generation

    void poll(token)
  }

  function observe(
    receipt: ExecutionReceipt,
  ): void {
    if (
      !state.receipt
      || !sameId(
        state.receipt.executionId,
        receipt.executionId,
      )
      || state.receipt.submittedAt
        !== receipt.submittedAt
    ) {
      pause()

      publish({
        ...EMPTY_EXECUTION_OBSERVATION,
        phase: 'observing',
        receipt: { ...receipt },
      })
    }

    if (state.phase !== 'paused') {
      resume()
    }
  }


  function observeRecovered(
    status: ExecutionStatus,
  ): void {
    const previous = state.recoveredFrom

    if (
      !previous
      || !sameId(
        previous.executionId,
        status.executionId,
      )
      || previous.submittedAt !== status.submittedAt
    ) {
      pause()

      const discovered =
        Object.freeze(structuredClone(status))

      publish({
        ...EMPTY_EXECUTION_OBSERVATION,
        phase: 'observing',
        recoveredFrom: discovered,
        status: discovered,
        latestSequence: discovered.latestEventSequence,
      })
    }

    if (state.phase !== 'paused') {
      resume()
    }
  }

  // ----------------------------------------------------------
  // Explicit observation recovery.
  // Never resubmit the execution.
  // ----------------------------------------------------------

  function retry(): boolean {
    if (
      active
      || state.phase !== 'paused'
    ) {
      return false
    }

    publish({
      ...state,
      phase: 'observing',
      error: null,
      consecutiveFailures: 0,
    })

    resume()

    return true
  }

  return {
    getSnapshot,
    subscribe,
    observe,
    observeRecovered,
    pause,
    clear,
    retry,
  }
}

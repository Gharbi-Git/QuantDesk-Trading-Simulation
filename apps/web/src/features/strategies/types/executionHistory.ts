import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import type {
  ExecutionHistoryResponse,
} from '../api/researchExecutionContracts'

export const DEFAULT_EXECUTION_HISTORY_LIMIT = 100

export const MAX_EXECUTION_HISTORY_LIMIT = 200

export const EXECUTION_HISTORY_TIMEOUT_MS = 15_000

export type ExecutionHistoryEntry =
  ExecutionHistoryResponse[number]

type HistoryScope = {
  projectId: string
  limit: number
}

type HistorySnapshot = HistoryScope & {
  entries: readonly ExecutionHistoryEntry[]
}

export type ExecutionHistoryState =
  | {
      phase: 'idle'
    }
  | (
      HistorySnapshot & {
        phase: 'loading'
      }
    )
  | (
      HistorySnapshot & {
        phase: 'ready'
      }
    )
  | (
      HistorySnapshot & {
        phase: 'error'
        reason: 'timeout' | 'transport'
      }
    )

function sameScope(
  a: HistoryScope,
  b: HistoryScope,
): boolean {
  return (
    a.projectId === b.projectId &&
    a.limit === b.limit
  )
}

export function isExecutionHistoryLimit(
  limit: number,
): boolean {
  return (
    Number.isSafeInteger(limit) &&
    limit >= 1 &&
    limit <= MAX_EXECUTION_HISTORY_LIMIT
  )
}

export function findExecutionHistoryEntry(
  entries: readonly ExecutionHistoryEntry[],
  executionId: string | null,
): ExecutionHistoryEntry | null {
  if (executionId === null) {
    return null
  }

  return entries.find(
    (entry) =>
      entry.status.executionId === executionId,
  ) ?? null
}

// ============================================================
// Persistent execution history controller
// ============================================================

export function createExecutionHistoryController(
  api: Pick<
    ResearchExecutionApiClient,
    'listProjectExecutions'
  >,

  timeoutMs = EXECUTION_HISTORY_TIMEOUT_MS,
) {
  if (
    !Number.isSafeInteger(timeoutMs) ||
    timeoutMs <= 0
  ) {
    throw new RangeError(
      'Invalid history request timeout',
    )
  }

  let state: ExecutionHistoryState = {
    phase: 'idle',
  }

  let generation = 0

  let active: AbortController | null = null

  const listeners = new Set<() => void>()

  function getSnapshot(): ExecutionHistoryState {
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
    next: ExecutionHistoryState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  function clear(): void {
    generation++

    active?.abort()

    active = null

    if (state.phase !== 'idle') {
      publish({
        phase: 'idle',
      })
    }
  }

  async function load(
    projectId: string,
    limit = DEFAULT_EXECUTION_HISTORY_LIMIT,
  ): Promise<boolean> {
    if (!isExecutionHistoryLimit(limit)) {
      throw new RangeError(
        'Execution history limit must be between 1 and 200',
      )
    }

    const scope: HistoryScope = {
      projectId,
      limit,
    }

    if (
      state.phase === 'loading' &&
      sameScope(state, scope)
    ) {
      return false
    }

    const previousEntries =
      state.phase !== 'idle' &&
      sameScope(state, scope)
        ? state.entries
        : []

    const requestGeneration = ++generation

    active?.abort()

    const abort = new AbortController()

    active = abort

    publish({
      phase: 'loading',
      ...scope,
      entries: previousEntries,
    })

    let timedOut = false

    const interrupted =
      new Promise<never>((_, reject) => {
        abort.signal.addEventListener(
          'abort',
          () => {
            reject(
              new Error(
                'History request interrupted',
              ),
            )
          },
          { once: true },
        )
      })

    const timer = setTimeout(() => {
      timedOut = true
      abort.abort()
    }, timeoutMs)

    try {
      const operation = Promise.resolve()
        .then(() => {
          if (abort.signal.aborted) {
            throw new Error(
              'History request interrupted',
            )
          }

          return api.listProjectExecutions(
            projectId,
            { limit },
            abort.signal,
          )
        })

      const entries = await Promise.race([
        operation,
        interrupted,
      ])

      if (
        generation !== requestGeneration
      ) {
        return false
      }

      publish({
        phase: 'ready',
        ...scope,
        entries: [...entries],
      })

      return true
    } catch {
      if (
        generation !== requestGeneration
      ) {
        return false
      }

      publish({
        phase: 'error',
        ...scope,
        entries: previousEntries,
        reason: timedOut
          ? 'timeout'
          : 'transport',
      })

      return false
    } finally {
      clearTimeout(timer)

      if (
        generation === requestGeneration
      ) {
        active = null
      }
    }
  }

  return {
    getSnapshot,
    subscribe,
    clear,
    load,
  }
}
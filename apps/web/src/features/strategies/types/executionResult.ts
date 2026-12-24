import type {
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import type {
  ExecutionResult,
} from '../api/researchExecutionEvidence'

import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

export type ResultSourceIdentity = Pick<
  ExecutionResult['reproducibility']['source'],
  | 'projectId'
  | 'revisionId'
  | 'entryPointFileId'
  | 'entryPointPath'
  | 'archiveDigest'
>

export type HistoricalResultSourceIdentity = Omit<
  ResultSourceIdentity,
  'archiveDigest'
>

type TerminalResultIdentity = {
  executionId: ExecutionStatus['executionId']
  resultId: ExecutionResult['resultId']
  state: ExecutionResult['state']
  submittedAt: ExecutionResult['submittedAt']
  completedAt: ExecutionResult['completedAt']
}

export type CommittedExecutionResultTarget =
  TerminalResultIdentity & {
    verification: 'committed-source'
    source: ResultSourceIdentity
  }

export type HistoricalExecutionResultTarget =
  TerminalResultIdentity & {
    verification: 'history-metadata'
    source: HistoricalResultSourceIdentity
  }

export type ExecutionResultTarget =
  | CommittedExecutionResultTarget
  | HistoricalExecutionResultTarget

// ============================================================
// 1. Verified terminal result target
// ============================================================

function terminalResultIdentity(
  status: ExecutionStatus,
): TerminalResultIdentity | null {
  if (
    !status.resultId ||
    !status.completedAt
  ) {
    return null
  }

  switch (status.state) {
    case 'SUCCEEDED':
    case 'FAILED':
    case 'CANCELLED':
    case 'TIMED_OUT':
      return {
        executionId: status.executionId,
        resultId: status.resultId,
        state: status.state,
        submittedAt: status.submittedAt,
        completedAt: status.completedAt,
      }

    default:
      return null
  }
}

export function createExecutionResultTarget(
  status: ExecutionStatus,
  source: ResultSourceIdentity,
): CommittedExecutionResultTarget | null {
  const identity =
    terminalResultIdentity(status)

  if (!identity) {
    return null
  }

  return {
    ...identity,

    verification: 'committed-source',

    source: {
      projectId: source.projectId,
      revisionId: source.revisionId,
      entryPointFileId: source.entryPointFileId,
      entryPointPath: source.entryPointPath,
      archiveDigest: source.archiveDigest,
    },
  }
}

export function createHistoricalExecutionResultTarget(
  status: ExecutionStatus,
  source: HistoricalResultSourceIdentity,
): HistoricalExecutionResultTarget | null {
  const identity =
    terminalResultIdentity(status)

  if (!identity) {
    return null
  }

  return {
    ...identity,

    verification: 'history-metadata',

    source: {
      projectId: source.projectId,
      revisionId: source.revisionId,
      entryPointFileId: source.entryPointFileId,
      entryPointPath: source.entryPointPath,
    },
  }
}

// ============================================================
// 2. Result identity consistency
// ============================================================
function sameSource(
  a: HistoricalResultSourceIdentity,
  b: HistoricalResultSourceIdentity,
): boolean {
  return (
    a.projectId === b.projectId &&
    a.revisionId === b.revisionId &&
    a.entryPointFileId === b.entryPointFileId &&
    a.entryPointPath === b.entryPointPath
  )
}

export function sameExecutionResultTarget(
  a: ExecutionResultTarget,
  b: ExecutionResultTarget,
): boolean {
  if (
    a.verification !== b.verification ||
    a.executionId !== b.executionId ||
    a.resultId !== b.resultId ||
    a.state !== b.state ||
    a.submittedAt !== b.submittedAt ||
    a.completedAt !== b.completedAt ||
    !sameSource(a.source, b.source)
  ) {
    return false
  }

  if (
    a.verification === 'committed-source' &&
    b.verification === 'committed-source'
  ) {
    return (
      a.source.archiveDigest ===
      b.source.archiveDigest
    )
  }

  return true
}

export function matchesExecutionResult(
  target: ExecutionResultTarget,
  result: ExecutionResult,
): boolean {
  const resultSource =
    result.reproducibility.source

  if (
    target.executionId !== result.executionId ||
    target.resultId !== result.resultId ||
    target.state !== result.state ||
    target.submittedAt !== result.submittedAt ||
    target.completedAt !== result.completedAt ||
    !sameSource(
      target.source,
      resultSource,
    )
  ) {
    return false
  }

  if (
    target.verification === 'committed-source'
  ) {
    return (
      target.source.archiveDigest ===
      resultSource.archiveDigest
    )
  }

  return true
}

// ============================================================
// 3. Numerical presentation without decimal conversion
// ============================================================

export function formatExecutionMetricValue(
  value: number | string,
): string {
  return Object.is(value, -0)
    ? '-0'
    : String(value)
}

// ============================================================
// 4. Result retrieval state
// ============================================================

export type ExecutionResultState =
  | {
      phase: 'idle'
    }
  | {
      phase: 'loading'
      target: ExecutionResultTarget
    }
  | {
      phase: 'not-ready'
      target: ExecutionResultTarget
    }
  | {
      phase: 'ready'
      target: ExecutionResultTarget
      result: ExecutionResult
    }
  | {
      phase: 'error'
      target: ExecutionResultTarget
      reason:
        | 'transport'
        | 'timeout'
        | 'inconsistent-result'
    }

export const EXECUTION_RESULT_TIMEOUT_MS = 15_000

function isResultNotReady(
  error: unknown,
): boolean {
  return (
    typeof error === 'object' &&
    error !== null &&
    'isResultNotReady' in error &&
    error.isResultNotReady === true
  )
}

// ============================================================
// 5. Result retrieval controller
// ============================================================

export function createExecutionResultController(
  api: Pick<
    ResearchExecutionApiClient,
    'getExecutionResult'
  >,

  timeoutMs = EXECUTION_RESULT_TIMEOUT_MS,
) {
  if (
    !Number.isSafeInteger(timeoutMs) ||
    timeoutMs <= 0
  ) {
    throw new RangeError(
      'Invalid result request timeout',
    )
  }

  let state: ExecutionResultState = {
    phase: 'idle',
  }

  let generation = 0

  let active: AbortController | null = null

  const listeners = new Set<() => void>()

  function getSnapshot(): ExecutionResultState {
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
    next: ExecutionResultState,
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

  async function request(
    target: ExecutionResultTarget,
  ): Promise<boolean> {
    const requestGeneration = ++generation

    active?.abort()

    const abort = new AbortController()

    active = abort

    publish({
      phase: 'loading',
      target,
    })

    let timedOut = false

    const interrupted =
      new Promise<never>((_, reject) => {
        abort.signal.addEventListener(
          'abort',
          () => {
            reject(
              new Error(
                'Result request interrupted',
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
              'Result request interrupted',
            )
          }

          return api.getExecutionResult(
            target.executionId,
            abort.signal,
          )
        })

      const result = await Promise.race([
        operation,
        interrupted,
      ])

      if (generation !== requestGeneration) {
        return false
      }

      if (!matchesExecutionResult(target, result)) {
        publish({
          phase: 'error',
          target,
          reason: 'inconsistent-result',
        })

        return false
      }

      publish({
        phase: 'ready',
        target,
        result,
      })

      return true
    } catch (error) {
      if (generation !== requestGeneration) {
        return false
      }

      if (
        !timedOut &&
        isResultNotReady(error)
      ) {
        publish({
          phase: 'not-ready',
          target,
        })
      } else {
        publish({
          phase: 'error',
          target,
          reason: timedOut
            ? 'timeout'
            : 'transport',
        })
      }

      return false
    } finally {
      clearTimeout(timer)

      if (generation === requestGeneration) {
        active = null
      }
    }
  }

  async function load(
    target: ExecutionResultTarget | null,
  ): Promise<boolean> {
    if (!target) {
      clear()

      return false
    }

    if (
      state.phase !== 'idle' &&
      sameExecutionResultTarget(
        state.target,
        target,
      )
    ) {
      return false
    }

    return request(target)
  }

  async function retry(
    target: ExecutionResultTarget,
  ): Promise<boolean> {
    if (
      (
        state.phase !== 'error' &&
        state.phase !== 'not-ready'
      ) ||
      !sameExecutionResultTarget(
        state.target,
        target,
      )
    ) {
      return false
    }

    return request(target)
  }

  return {
    getSnapshot,
    subscribe,
    clear,
    load,
    retry,
  }
}
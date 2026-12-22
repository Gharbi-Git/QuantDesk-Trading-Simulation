import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import type {
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import type {
  ExecutionResult,
} from '../api/researchExecutionEvidence'

import {
  decodeExecutionResult,
} from '../api/researchExecutionValidation'

import scriptFixture from '../../../../../../contracts/fixtures/executions/research/valid/b-result-script.json'

import {
  createExecutionHistoryController,
  DEFAULT_EXECUTION_HISTORY_LIMIT,
  EXECUTION_HISTORY_TIMEOUT_MS,
  findExecutionHistoryEntry,
  isExecutionHistoryLimit,
} from '../types/executionHistory'

import type {
  ExecutionHistoryEntry,
} from '../types/executionHistory'

import {
  createExecutionResultTarget,
  createHistoricalExecutionResultTarget,
  matchesExecutionResult,
  sameExecutionResultTarget,
} from '../types/executionResult'

const RESULT = decodeExecutionResult(
  scriptFixture,
  scriptFixture.executionId,
)

const SOURCE =
  RESULT.reproducibility.source

const PROJECT_ID =
  SOURCE.projectId

const OTHER_PROJECT_ID =
  'project-002'

const STATUS: ExecutionStatus = {
  contractVersion: '1.0',

  executionId: RESULT.executionId,

  state: 'SUCCEEDED',

  stateRevision: 5,

  latestEventSequence: 8,

  submittedAt: RESULT.submittedAt,

  startedAt: RESULT.submittedAt,

  stateChangedAt: RESULT.completedAt,

  completedAt: RESULT.completedAt,

  resultId: RESULT.resultId,
}

const ENTRY: ExecutionHistoryEntry = {
  status: STATUS,

  revisionId: SOURCE.revisionId,

  entryPointFileId: SOURCE.entryPointFileId,

  entryPointPath: SOURCE.entryPointPath,
}

const OTHER_ENTRY: ExecutionHistoryEntry = {
  ...ENTRY,

  status: {
    ...STATUS,
    executionId: 'execution-002',
    resultId: 'result-002',
  },
}

const ENTRIES = [
  ENTRY,
  OTHER_ENTRY,
]

function deferred<T>() {
  let resolve!: (value: T) => void

  const promise = new Promise<T>((res) => {
    resolve = res
  })

  return {
    promise,
    resolve,
  }
}

describe('Execution history scope and selection', () => {
  it('accepts supported history limits', () => {
    for (const limit of [1, 50, 100, 200]) {
      expect(
        isExecutionHistoryLimit(limit),
      ).toBe(true)
    }
  })

  it('rejects unsupported history limits', () => {
    for (const limit of [
      0,
      -1,
      201,
      1.5,
      NaN,
      Infinity,
    ]) {
      expect(
        isExecutionHistoryLimit(limit),
      ).toBe(false)
    }
  })

  it('finds a historical execution by exact identity', () => {
    expect(
      findExecutionHistoryEntry(
        ENTRIES,
        OTHER_ENTRY.status.executionId,
      ),
    ).toBe(OTHER_ENTRY)
  })

  it('does not substitute another execution for a missing selection', () => {
    expect(
      findExecutionHistoryEntry(
        ENTRIES,
        'missing-execution',
      ),
    ).toBeNull()

    expect(
      findExecutionHistoryEntry(
        ENTRIES,
        null,
      ),
    ).toBeNull()
  })
})

describe('Persistent execution history retrieval', () => {
  it('starts idle without requesting history', () => {
    const listProjectExecutions = vi.fn()

    const controller =
      createExecutionHistoryController({
        listProjectExecutions,
      })

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'idle',
    })

    expect(
      listProjectExecutions,
    ).not.toHaveBeenCalled()
  })

  it('requests the exact project and explicit history limit', async () => {
    const listProjectExecutions = vi.fn(
      async () => ENTRIES,
    )

    const controller =
      createExecutionHistoryController({
        listProjectExecutions,
      })

    expect(
      await controller.load(
        PROJECT_ID,
        50,
      ),
    ).toBe(true)

    expect(
      listProjectExecutions,
    ).toHaveBeenCalledWith(
      PROJECT_ID,
      { limit: 50 },
      expect.any(AbortSignal),
    )

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'ready',
      projectId: PROJECT_ID,
      limit: 50,
    })
  })

  it('uses the default bounded history limit', async () => {
    const listProjectExecutions = vi.fn(
      async () => [],
    )

    const controller =
      createExecutionHistoryController({
        listProjectExecutions,
      })

    await controller.load(PROJECT_ID)

    expect(
      listProjectExecutions,
    ).toHaveBeenCalledWith(
      PROJECT_ID,
      {
        limit: DEFAULT_EXECUTION_HISTORY_LIMIT,
      },
      expect.any(AbortSignal),
    )
  })

  it('accepts an empty authoritative history response', async () => {
    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn(
          async () => [],
        ),
      })

    expect(
      await controller.load(PROJECT_ID),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'ready',
      projectId: PROJECT_ID,
      limit: DEFAULT_EXECUTION_HISTORY_LIMIT,
      entries: [],
    })
  })

  it('preserves the server supplied execution order', async () => {
    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn(
          async () => ENTRIES,
        ),
      })

    await controller.load(PROJECT_ID)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'ready',
      entries: ENTRIES,
    })
  })

  it('rejects invalid limits before accessing the API', async () => {
    const listProjectExecutions = vi.fn()

    const controller =
      createExecutionHistoryController({
        listProjectExecutions,
      })

    await expect(
      controller.load(PROJECT_ID, 201),
    ).rejects.toThrow(RangeError)

    expect(
      listProjectExecutions,
    ).not.toHaveBeenCalled()
  })

  it('does not overlap duplicate requests for the same history scope', async () => {
    const pending =
      deferred<ExecutionHistoryEntry[]>()

    const listProjectExecutions = vi.fn(
      () => pending.promise,
    )

    const controller =
      createExecutionHistoryController({
        listProjectExecutions,
      })

    const request =
      controller.load(PROJECT_ID)

    expect(
      controller.getSnapshot().phase,
    ).toBe('loading')

    expect(
      await controller.load(PROJECT_ID),
    ).toBe(false)

    pending.resolve(ENTRIES)

    expect(
      await request,
    ).toBe(true)

    expect(
      listProjectExecutions,
    ).toHaveBeenCalledTimes(1)
  })

  it('retains accepted entries while refreshing the same history scope', async () => {
    const pending =
      deferred<ExecutionHistoryEntry[]>()

    const listProjectExecutions = vi.fn()
      .mockResolvedValueOnce(ENTRIES)
      .mockReturnValueOnce(pending.promise)

    const controller =
      createExecutionHistoryController({
        listProjectExecutions,
      })

    await controller.load(PROJECT_ID)

    const refresh =
      controller.load(PROJECT_ID)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'loading',
      entries: ENTRIES,
    })

    pending.resolve([OTHER_ENTRY])

    await refresh

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'ready',
      entries: [OTHER_ENTRY],
    })
  })

  it('retains previously accepted entries after a failed same-scope refresh', async () => {
    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn()
          .mockResolvedValueOnce(ENTRIES)
          .mockRejectedValueOnce(
            new Error('Network unavailable'),
          ),
      })

    await controller.load(PROJECT_ID)

    expect(
      await controller.load(PROJECT_ID),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'error',
      reason: 'transport',
      entries: ENTRIES,
    })
  })

  it('clears previous project entries when changing history scope', async () => {
    const pending =
      deferred<ExecutionHistoryEntry[]>()

    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn()
          .mockResolvedValueOnce(ENTRIES)
          .mockReturnValueOnce(pending.promise),
      })

    await controller.load(PROJECT_ID)

    const request =
      controller.load(OTHER_PROJECT_ID)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'loading',
      projectId: OTHER_PROJECT_ID,
      entries: [],
    })

    pending.resolve([])

    await request

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'ready',
      projectId: OTHER_PROJECT_ID,
      entries: [],
    })
  })

  it('recovers through an explicit history refresh after a transport error', async () => {
    const listProjectExecutions = vi.fn()
      .mockRejectedValueOnce(
        new Error('Connection unavailable'),
      )
      .mockResolvedValueOnce(ENTRIES)

    const controller =
      createExecutionHistoryController({
        listProjectExecutions,
      })

    expect(
      await controller.load(PROJECT_ID),
    ).toBe(false)

    expect(
      await controller.load(PROJECT_ID),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'ready',
      entries: ENTRIES,
    })
  })

  it('bounds stalled history retrieval and aborts the transport', async () => {
    vi.useFakeTimers()

    try {
      const pending =
        deferred<ExecutionHistoryEntry[]>()

      let signal: AbortSignal | undefined

      const controller =
        createExecutionHistoryController({
          listProjectExecutions: vi.fn(
            (
              _projectId: string,
              _query?: { limit?: number },
              requestSignal?: AbortSignal,
            ) => {
              signal = requestSignal

              return pending.promise
            },
          ),
        })

      const request =
        controller.load(PROJECT_ID)

      await vi.advanceTimersByTimeAsync(
        EXECUTION_HISTORY_TIMEOUT_MS,
      )

      expect(await request).toBe(false)

      expect(signal?.aborted).toBe(true)

      expect(
        controller.getSnapshot(),
      ).toMatchObject({
        phase: 'error',
        reason: 'timeout',
        entries: [],
      })
    } finally {
      vi.useRealTimers()
    }
  })

  it('ignores late history evidence after controller cleanup', async () => {
    const pending =
      deferred<ExecutionHistoryEntry[]>()

    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn(
          () => pending.promise,
        ),
      })

    const request =
      controller.load(PROJECT_ID)

    await Promise.resolve()

    controller.clear()

    expect(await request).toBe(false)

    pending.resolve(ENTRIES)

    await Promise.resolve()

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'idle',
    })
  })

  it('ignores previous project responses after switching projects', async () => {
    const first =
      deferred<ExecutionHistoryEntry[]>()

    const second =
      deferred<ExecutionHistoryEntry[]>()

    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn()
          .mockReturnValueOnce(first.promise)
          .mockReturnValueOnce(second.promise),
      })

    const oldRequest =
      controller.load(PROJECT_ID)

    await Promise.resolve()

    const newRequest =
      controller.load(OTHER_PROJECT_ID)

    expect(
      await oldRequest,
    ).toBe(false)

    first.resolve(ENTRIES)

    second.resolve([OTHER_ENTRY])

    expect(
      await newRequest,
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'ready',
      projectId: OTHER_PROJECT_ID,
      entries: [OTHER_ENTRY],
    })
  })

  it('does not reuse evidence across different history limits', async () => {
    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn()
          .mockResolvedValueOnce(ENTRIES)
          .mockRejectedValueOnce(
            new Error('Unavailable'),
          ),
      })

    await controller.load(PROJECT_ID, 50)

    expect(
      await controller.load(PROJECT_ID, 200),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'error',
      projectId: PROJECT_ID,
      limit: 200,
      entries: [],
    })
  })

  it('publishes history snapshots to subscribed consumers', async () => {
    const controller =
      createExecutionHistoryController({
        listProjectExecutions: vi.fn(
          async () => ENTRIES,
        ),
      })

    const phases: string[] = []

    const unsubscribe = controller.subscribe(
      () => {
        phases.push(
          controller.getSnapshot().phase,
        )
      },
    )

    await controller.load(PROJECT_ID)

    controller.clear()

    unsubscribe()

    expect(phases).toEqual([
      'loading',
      'ready',
      'idle',
    ])
  })
})

describe('Historical terminal result inspection', () => {
  it('creates a target using the authoritative history metadata', () => {
    const target =
      createHistoricalExecutionResultTarget(
        STATUS,
        SOURCE,
      )!

    expect(target).toMatchObject({
      verification: 'history-metadata',
      executionId: RESULT.executionId,
      resultId: RESULT.resultId,
      source: {
        projectId: SOURCE.projectId,
        revisionId: SOURCE.revisionId,
        entryPointFileId: SOURCE.entryPointFileId,
        entryPointPath: SOURCE.entryPointPath,
      },
    })

    expect(
      matchesExecutionResult(
        target,
        RESULT,
      ),
    ).toBe(true)
  })

  it('does not create a result target for a nonterminal history entry', () => {
    const active: ExecutionStatus = {
      contractVersion: '1.0',
      executionId: RESULT.executionId,
      state: 'RUNNING',
      stateRevision: 3,
      latestEventSequence: 3,
      submittedAt: RESULT.submittedAt,
      stateChangedAt: RESULT.submittedAt,
      startedAt: RESULT.submittedAt,
    }

    expect(
      createHistoricalExecutionResultTarget(
        active,
        SOURCE,
      ),
    ).toBeNull()
  })

  it('rejects historical results with mismatched project revision or entry point', () => {
    const target =
      createHistoricalExecutionResultTarget(
        STATUS,
        SOURCE,
      )!

    for (const change of [
      { projectId: 'other-project' },
      { revisionId: 'other-revision' },
      { entryPointFileId: 'other-file' },
      { entryPointPath: 'other.py' },
    ]) {
      expect(
        matchesExecutionResult(
          {
            ...target,
            source: {
              ...target.source,
              ...change,
            },
          },
          RESULT,
        ),
      ).toBe(false)
    }
  })

  it('preserves strict committed-source digest verification without inventing a historical digest', () => {
    const historical =
      createHistoricalExecutionResultTarget(
        STATUS,
        SOURCE,
      )!

    expect(
      Object.hasOwn(
        historical.source,
        'archiveDigest',
      ),
    ).toBe(false)

    const alteredResult: ExecutionResult = {
      ...RESULT,

      reproducibility: {
        ...RESULT.reproducibility,

        source: {
          ...SOURCE,
          archiveDigest:
            'sha256:' + 'f'.repeat(64),
        },
      },
    }

    const committed =
      createExecutionResultTarget(
        STATUS,
        SOURCE,
      )!

    expect(
      matchesExecutionResult(
        committed,
        alteredResult,
      ),
    ).toBe(false)

    expect(
      matchesExecutionResult(
        historical,
        alteredResult,
      ),
    ).toBe(true)
  })

  it('keeps committed-source and historical result verification distinct', () => {
    const historical =
      createHistoricalExecutionResultTarget(
        STATUS,
        SOURCE,
      )!

    const committed =
      createExecutionResultTarget(
        STATUS,
        SOURCE,
      )!

    expect(
      sameExecutionResultTarget(
        historical,
        committed,
      ),
    ).toBe(false)
  })
})
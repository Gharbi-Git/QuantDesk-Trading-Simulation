import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  ResearchExecutionApiError,
} from '../api/researchExecutionApi'

import {
  decodeExecutionResult,
} from '../api/researchExecutionValidation'

import type {
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import type {
  ExecutionResult,
} from '../api/researchExecutionEvidence'

import scriptFixture from '../../../../../../contracts/fixtures/executions/research/valid/b-result-script.json'

import {
  createExecutionResultController,
  createExecutionResultTarget,
  EXECUTION_RESULT_TIMEOUT_MS,
  formatExecutionMetricValue,
  matchesExecutionResult,
  sameExecutionResultTarget,
} from '../types/executionResult'

import type {
  ExecutionResultTarget,
} from '../types/executionResult'

const RESULT = decodeExecutionResult(
  scriptFixture,
  scriptFixture.executionId,
)

const STATUS: ExecutionStatus = {
  contractVersion: '1.0',
  executionId: RESULT.executionId,
  state: 'SUCCEEDED',
  stateRevision: 5,
  latestEventSequence: 8,
  submittedAt: RESULT.submittedAt,
  stateChangedAt: RESULT.completedAt,
  completedAt: RESULT.completedAt,
  startedAt: RESULT.submittedAt,
  resultId: RESULT.resultId,
}

const SOURCE = RESULT.reproducibility.source

const TARGET =
  createExecutionResultTarget(STATUS, SOURCE)!

const NEXT_RESULT: ExecutionResult = {
  ...RESULT,
  executionId: 'execution-002',
  resultId: 'result-002',
}

const NEXT_TARGET: ExecutionResultTarget = {
  ...TARGET,
  executionId: NEXT_RESULT.executionId,
  resultId: NEXT_RESULT.resultId,
}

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

describe('Terminal execution result identity', () => {
  it('does not create a result target for an active execution', () => {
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
      createExecutionResultTarget(active, SOURCE),
    ).toBeNull()
  })

  it('requires persistent terminal result identity', () => {
    const incomplete: ExecutionStatus = {
      ...STATUS,
      resultId: undefined,
    }

    expect(
      createExecutionResultTarget(
        incomplete,
        SOURCE,
      ),
    ).toBeNull()
  })

  it('captures the original committed source identity', () => {
    expect(TARGET).toMatchObject({
      executionId: RESULT.executionId,
      resultId: RESULT.resultId,
      state: 'SUCCEEDED',
      source: {
        projectId: SOURCE.projectId,
        revisionId: SOURCE.revisionId,
        entryPointFileId: SOURCE.entryPointFileId,
        entryPointPath: SOURCE.entryPointPath,
        archiveDigest: SOURCE.archiveDigest,
      },
    })

    expect(TARGET.source).not.toBe(SOURCE)
  })

  it('accepts a result matching all verified terminal evidence', () => {
    expect(
      matchesExecutionResult(TARGET, RESULT),
    ).toBe(true)
  })

  it('rejects a different execution or result identity', () => {
    expect(
      matchesExecutionResult(
        {
          ...TARGET,
          executionId: 'other-execution',
        },
        RESULT,
      ),
    ).toBe(false)

    expect(
      matchesExecutionResult(
        {
          ...TARGET,
          resultId: 'other-result',
        },
        RESULT,
      ),
    ).toBe(false)
  })

  it('rejects mismatched terminal outcomes and timestamps', () => {
    expect(
      matchesExecutionResult(
        {
          ...TARGET,
          state: 'FAILED',
        },
        RESULT,
      ),
    ).toBe(false)

    expect(
      matchesExecutionResult(
        {
          ...TARGET,
          completedAt: '2026-12-01T12:00:00Z',
        },
        RESULT,
      ),
    ).toBe(false)

    expect(
      matchesExecutionResult(
        {
          ...TARGET,
          submittedAt: '2026-12-01T11:00:00Z',
        },
        RESULT,
      ),
    ).toBe(false)
  })

  it('rejects a mismatch in any committed source identity field', () => {
    const changes = [
      { projectId: 'other-project' },
      { revisionId: 'other-revision' },
      { entryPointFileId: 'other-file' },
      { entryPointPath: 'other.py' },
      {
        archiveDigest:
          'sha256:' + 'f'.repeat(64),
      },
    ]

    for (const change of changes) {
      expect(
        matchesExecutionResult(
          {
            ...TARGET,
            source: {
              ...TARGET.source,
              ...change,
            },
          },
          RESULT,
        ),
      ).toBe(false)
    }

    expect(
      sameExecutionResultTarget(
        TARGET,
        NEXT_TARGET,
      ),
    ).toBe(false)
  })

  it('preserves exact decimal strings without Number conversion', () => {
    const decimal =
      '9007199254740993.00001'

    expect(
      formatExecutionMetricValue(decimal),
    ).toBe(decimal)

    expect(
      formatExecutionMetricValue(1.25),
    ).toBe('1.25')

    expect(
      formatExecutionMetricValue(-0),
    ).toBe('-0')
  })
})

describe('Execution result retrieval', () => {
  it('starts idle without accessing the API', () => {
    const getExecutionResult = vi.fn()

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'idle',
    })

    expect(
      getExecutionResult,
    ).not.toHaveBeenCalled()
  })

  it('does not retrieve evidence without a terminal target', async () => {
    const getExecutionResult = vi.fn()

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    expect(
      await controller.load(null),
    ).toBe(false)

    expect(
      getExecutionResult,
    ).not.toHaveBeenCalled()
  })

  it('locks retrieval synchronously and does not overlap duplicate requests', async () => {
    const pending =
      deferred<ExecutionResult>()

    const getExecutionResult = vi.fn(
      () => pending.promise,
    )

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    const request =
      controller.load(TARGET)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'loading',
      target: TARGET,
    })

    expect(
      await controller.load(TARGET),
    ).toBe(false)

    pending.resolve(RESULT)

    expect(await request).toBe(true)

    expect(
      getExecutionResult,
    ).toHaveBeenCalledTimes(1)
  })

  it('retrieves validated result evidence with an abort signal', async () => {
    const getExecutionResult = vi.fn(
      async () => RESULT,
    )

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    expect(
      await controller.load(TARGET),
    ).toBe(true)

    expect(
      getExecutionResult,
    ).toHaveBeenCalledWith(
      TARGET.executionId,
      expect.any(AbortSignal),
    )

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'ready',
      target: TARGET,
      result: RESULT,
    })
  })

  it('preserves RESULT_NOT_READY as a separate recovery phase', async () => {
    const controller =
      createExecutionResultController({
        getExecutionResult: vi.fn(
          async () => {
            throw new ResearchExecutionApiError(
              409,
              'RESULT_NOT_READY',
              'Result is not ready',
              true,
            )
          },
        ),
      })

    expect(
      await controller.load(TARGET),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'not-ready',
      target: TARGET,
    })
  })

  it('recovers result evidence through an explicit retry', async () => {
    const getExecutionResult = vi.fn()
      .mockRejectedValueOnce(
        new ResearchExecutionApiError(
          409,
          'RESULT_NOT_READY',
          'Result is not ready',
          true,
        ),
      )
      .mockResolvedValueOnce(RESULT)

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    expect(
      await controller.load(TARGET),
    ).toBe(false)

    expect(
      await controller.retry(TARGET),
    ).toBe(true)

    expect(
      controller.getSnapshot().phase,
    ).toBe('ready')

    expect(
      getExecutionResult,
    ).toHaveBeenCalledTimes(2)
  })

  it('does not expose a structurally valid result with a different identity', async () => {
    const controller =
      createExecutionResultController({
        getExecutionResult: vi.fn(
          async () => NEXT_RESULT,
        ),
      })

    expect(
      await controller.load(TARGET),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'error',
      target: TARGET,
      reason: 'inconsistent-result',
    })
  })

  it('reports transport failures without modifying execution settlement', async () => {
    const controller =
      createExecutionResultController({
        getExecutionResult: vi.fn(
          async () => {
            throw new Error('Connection unavailable')
          },
        ),
      })

    expect(
      await controller.load(TARGET),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'error',
      target: TARGET,
      reason: 'transport',
    })
  })

  it('only retries the existing failed result target', async () => {
    const getExecutionResult = vi.fn()
      .mockRejectedValueOnce(
        new Error('Connection unavailable'),
      )
      .mockResolvedValueOnce(RESULT)

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    expect(
      await controller.retry(TARGET),
    ).toBe(false)

    await controller.load(TARGET)

    expect(
      await controller.retry(NEXT_TARGET),
    ).toBe(false)

    expect(
      await controller.retry(TARGET),
    ).toBe(true)

    expect(
      await controller.retry(TARGET),
    ).toBe(false)

    expect(
      getExecutionResult,
    ).toHaveBeenCalledTimes(2)
  })

  it('times out stalled retrieval without changing the execution outcome', async () => {
    vi.useFakeTimers()

    try {
      let signal: AbortSignal | undefined

      const pending =
        deferred<ExecutionResult>()

      const controller =
        createExecutionResultController({
          getExecutionResult: vi.fn(
            (
              _executionId: string,
              requestSignal?: AbortSignal,
            ) => {
              signal = requestSignal

              return pending.promise
            },
          ),
        })

      const request =
        controller.load(TARGET)

      await vi.advanceTimersByTimeAsync(
        EXECUTION_RESULT_TIMEOUT_MS,
      )

      expect(
        await request,
      ).toBe(false)

      expect(signal?.aborted).toBe(true)

      expect(
        controller.getSnapshot(),
      ).toEqual({
        phase: 'error',
        target: TARGET,
        reason: 'timeout',
      })
    } finally {
      vi.useRealTimers()
    }
  })

  it('ignores late result evidence after clearing the current target', async () => {
    const pending =
      deferred<ExecutionResult>()

    const controller =
      createExecutionResultController({
        getExecutionResult: vi.fn(
          () => pending.promise,
        ),
      })

    const request =
      controller.load(TARGET)

    await Promise.resolve()

    controller.clear()

    expect(
      await request,
    ).toBe(false)

    pending.resolve(RESULT)

    await Promise.resolve()

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'idle',
    })
  })

  it('isolates a new execution result from previous in-flight retrieval', async () => {
    const first =
      deferred<ExecutionResult>()

    const second =
      deferred<ExecutionResult>()

    const getExecutionResult = vi.fn()
      .mockReturnValueOnce(first.promise)
      .mockReturnValueOnce(second.promise)

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    const oldRequest =
      controller.load(TARGET)

    await Promise.resolve()

    const newRequest =
      controller.load(NEXT_TARGET)

    expect(
      await oldRequest,
    ).toBe(false)

    first.resolve(RESULT)

    second.resolve(NEXT_RESULT)

    expect(
      await newRequest,
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'ready',
      target: NEXT_TARGET,
      result: NEXT_RESULT,
    })
  })

  it('does not reload an already retrieved immutable result', async () => {
    const getExecutionResult = vi.fn(
      async () => RESULT,
    )

    const controller =
      createExecutionResultController({
        getExecutionResult,
      })

    await controller.load(TARGET)

    expect(
      await controller.load({
        ...TARGET,
      }),
    ).toBe(false)

    expect(
      getExecutionResult,
    ).toHaveBeenCalledTimes(1)
  })

  it('publishes immutable retrieval snapshots to subscribers', async () => {
    const controller =
      createExecutionResultController({
        getExecutionResult: vi.fn(
          async () => RESULT,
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

    await controller.load(TARGET)

    controller.clear()

    unsubscribe()

    expect(phases).toEqual([
      'loading',
      'ready',
      'idle',
    ])
  })

  it('ignores evidence arriving after a retrieval timeout', async () => {
    vi.useFakeTimers()

    try {
      const pending =
        deferred<ExecutionResult>()

      const controller =
        createExecutionResultController(
          {
            getExecutionResult: vi.fn(
              () => pending.promise,
            ),
          },
          100,
        )

      const request =
        controller.load(TARGET)

      await vi.advanceTimersByTimeAsync(100)

      expect(
        await request,
      ).toBe(false)

      const failed =
        controller.getSnapshot()

      pending.resolve(RESULT)

      await Promise.resolve()

      expect(
        controller.getSnapshot(),
      ).toBe(failed)
    } finally {
      vi.useRealTimers()
    }
  })
})
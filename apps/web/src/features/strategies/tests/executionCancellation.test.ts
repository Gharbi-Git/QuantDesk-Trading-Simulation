import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import type {
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import {
  createExecutionCancellationController,
  describeExecutionCancellation,
  executionCancellationBlockReason,
  EXECUTION_CANCELLATION_TIMEOUT_MS,
} from '../types/executionCancellation'

import type {
  ExecutionCancellationState,
  ExecutionCancellationTarget,
} from '../types/executionCancellation'

const EXECUTION_ID =
  '10000000-0000-4000-8000-000000000001'

const OTHER_EXECUTION_ID =
  '10000000-0000-4000-8000-000000000002'

const RESULT_ID =
  '20000000-0000-4000-8000-000000000001'

const NOW = '2026-11-30T17:00:00Z'

const IDLE: ExecutionCancellationState = {
  phase: 'idle',
}

function status(
  state: ExecutionStatus['state'],
  executionId = EXECUTION_ID,
  revision = 1,
): ExecutionStatus {
  const base = {
    contractVersion: '1.0' as const,
    executionId,
    stateRevision: revision,
    latestEventSequence: revision,
    submittedAt: NOW,
    stateChangedAt: NOW,
  }

  switch (state) {
    case 'RUNNING':
      return {
        ...base,
        state,
        startedAt: NOW,
      }

    case 'STOPPING':
      return {
        ...base,
        state,
        startedAt: NOW,
        stopReason: 'USER_CANCELLED',
        stopRequestedAt: NOW,
      }

    case 'CANCELLED':
      return {
        ...base,
        state,
        completedAt: NOW,
        resultId: RESULT_ID,
        stopReason: 'USER_CANCELLED',
        stopRequestedAt: NOW,
      }

    case 'SUCCEEDED':
      return {
        ...base,
        state,
        startedAt: NOW,
        completedAt: NOW,
        resultId: RESULT_ID,
      }

    case 'FAILED':
      return {
        ...base,
        state,
        completedAt: NOW,
        resultId: RESULT_ID,
        error: {
          code: 'PROCESS_FAILED',
          message: 'Execution failed',
          retryable: false,
        },
      }

    case 'TIMED_OUT':
      return {
        ...base,
        state,
        completedAt: NOW,
        resultId: RESULT_ID,
        stopReason: 'DEADLINE_EXCEEDED',
        stopRequestedAt: NOW,
      }

    default:
      return {
        ...base,
        state,
      }
  }
}

function target(
  observedStatus: ExecutionStatus | null =
    status('QUEUED'),
  executionId = EXECUTION_ID,
): ExecutionCancellationTarget {
  return {
    executionId,
    status: observedStatus,
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void
  let reject!: (reason?: unknown) => void

  const promise = new Promise<T>((res, rej) => {
    resolve = res
    reject = rej
  })

  return {
    promise,
    resolve,
    reject,
  }
}

describe('Execution cancellation eligibility', () => {
  it('requires an admitted execution identity', () => {
    expect(
      executionCancellationBlockReason(null, IDLE),
    ).toBe('No admitted execution to stop')
  })

  it('permits cancellation before the first status response', () => {
    expect(
      executionCancellationBlockReason(
        target(null),
        IDLE,
      ),
    ).toBeNull()
  })

  it('permits cancellation of queued preparing and running executions', () => {
    const states = [
      'QUEUED',
      'PREPARING',
      'RUNNING',
    ] as const

    for (const state of states) {
      expect(
        executionCancellationBlockReason(
          target(status(state)),
          IDLE,
        ),
      ).toBeNull()
    }
  })

  it('blocks cancellation of stopping finalizing reconciling and terminal executions', () => {
    const states = [
      'STOPPING',
      'FINALIZING',
      'RECONCILING',
      'SUCCEEDED',
      'FAILED',
      'CANCELLED',
      'TIMED_OUT',
    ] as const

    for (const state of states) {
      expect(
        executionCancellationBlockReason(
          target(status(state)),
          IDLE,
        ),
      ).not.toBeNull()
    }
  })

  it('rejects status evidence belonging to another execution', () => {
    expect(
      executionCancellationBlockReason(
        target(
          status(
            'RUNNING',
            OTHER_EXECUTION_ID,
          ),
        ),
        IDLE,
      ),
    ).toBe(
      'Execution status identity does not match',
    )
  })

  it('blocks additional Stop requests when a stop reason is present', () => {
    const observed: ExecutionStatus = {
      ...status('RUNNING'),
      stopReason: 'USER_CANCELLED',
      stopRequestedAt: NOW,
    }

    expect(
      executionCancellationBlockReason(
        target(observed),
        IDLE,
      ),
    ).not.toBeNull()
  })
})

describe('Execution cancellation requests', () => {
  it('starts idle without contacting the cancellation endpoint', () => {
    const cancelExecution = vi.fn()

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'idle',
    })

    expect(cancelExecution).not.toHaveBeenCalled()
  })

  it('locks synchronously and rejects duplicate requests', async () => {
    const pending = deferred<ExecutionStatus>()

    const cancelExecution = vi.fn(
      () => pending.promise,
    )

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    const request = controller.request(target())

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'requesting',
      executionId: EXECUTION_ID,
    })

    expect(
      await controller.request(target()),
    ).toBe(false)

    expect(cancelExecution).toHaveBeenCalledTimes(1)

    expect(
      cancelExecution,
    ).toHaveBeenCalledWith(
      EXECUTION_ID,
      expect.any(AbortSignal),
    )

    pending.resolve(
      status('CANCELLED', EXECUTION_ID, 2),
    )

    expect(await request).toBe(true)
  })

  it('accepts immediate cancellation of a queued execution', async () => {
    const response =
      status('CANCELLED', EXECUTION_ID, 2)

    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () => response,
        ),
      })

    expect(
      await controller.request(target()),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'acknowledged',
      executionId: EXECUTION_ID,
      status: response,
    })
  })

  it('preserves STOPPING without claiming terminal cancellation', async () => {
    const response =
      status('STOPPING', EXECUTION_ID, 4)

    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () => response,
        ),
      })

    expect(
      await controller.request(
        target(
          status('RUNNING', EXECUTION_ID, 3),
        ),
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'acknowledged',
      status: {
        state: 'STOPPING',
        stopReason: 'USER_CANCELLED',
      },
    })
  })

  it('accepts natural completion winning the cancellation race', async () => {
    const response =
      status('SUCCEEDED', EXECUTION_ID, 4)

    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () => response,
        ),
      })

    expect(
      await controller.request(
        target(
          status('RUNNING', EXECUTION_ID, 3),
        ),
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'acknowledged',
      status: {
        state: 'SUCCEEDED',
      },
    })
  })

  it('accepts finalizing or reconciling responses without inventing cancellation success', async () => {
    for (const state of [
      'FINALIZING',
      'RECONCILING',
    ] as const) {
      const controller =
        createExecutionCancellationController({
          cancelExecution: vi.fn(
            async () =>
              status(state, EXECUTION_ID, 4),
          ),
        })

      expect(
        await controller.request(
          target(
            status('RUNNING', EXECUTION_ID, 3),
          ),
        ),
      ).toBe(true)

      expect(
        controller.getSnapshot(),
      ).toMatchObject({
        phase: 'acknowledged',
        status: {
          state,
        },
      })
    }
  })

  it('blocks repeated requests after an acknowledgement', async () => {
    const cancelExecution = vi.fn(
      async () =>
        status('STOPPING', EXECUTION_ID, 2),
    )

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    await controller.request(target())

    expect(
      await controller.request(target()),
    ).toBe(false)

    expect(cancelExecution).toHaveBeenCalledTimes(1)
  })

  it('publishes cancellation changes to subscribers', async () => {
    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () =>
            status('CANCELLED', EXECUTION_ID, 2),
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

    await controller.request(target())

    unsubscribe()

    expect(phases).toEqual([
      'requesting',
      'acknowledged',
    ])
  })

  it('does not send requests for missing or terminal targets', async () => {
    const cancelExecution = vi.fn()

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    expect(
      await controller.request(null),
    ).toBe(false)

    expect(
      await controller.request(
        target(status('CANCELLED')),
      ),
    ).toBe(false)

    expect(cancelExecution).not.toHaveBeenCalled()
  })
})

describe('Uncertain cancellation recovery', () => {
  it('preserves failed HTTP communication as uncertain', async () => {
    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () => {
            throw new Error('Network unavailable')
          },
        ),
      })

    expect(
      await controller.request(target()),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'uncertain',
      executionId: EXECUTION_ID,
      failure: 'transport',
    })

    expect(
      executionCancellationBlockReason(
        target(),
        controller.getSnapshot(),
      ),
    ).toBeNull()
  })

  it('retries the same execution identity explicitly', async () => {
    const cancelExecution = vi.fn()
      .mockRejectedValueOnce(
        new Error('Response unavailable'),
      )
      .mockResolvedValueOnce(
        status('STOPPING', EXECUTION_ID, 2),
      )

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    expect(
      await controller.request(target()),
    ).toBe(false)

    expect(
      await controller.request(target()),
    ).toBe(true)

    expect(cancelExecution).toHaveBeenCalledTimes(2)

    expect(
      cancelExecution.mock.calls.map(
        (call) => call[0],
      ),
    ).toEqual([
      EXECUTION_ID,
      EXECUTION_ID,
    ])
  })

  it('preserves uncertainty after another failed retry', async () => {
    const cancelExecution = vi.fn()
      .mockRejectedValue(
        new Error('Unavailable'),
      )

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    await controller.request(target())
    await controller.request(target())

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'uncertain',
      executionId: EXECUTION_ID,
    })

    expect(cancelExecution).toHaveBeenCalledTimes(2)
  })

  it('bounds a stalled cancellation request and aborts its transport', async () => {
    vi.useFakeTimers()

    try {
      const pending = deferred<ExecutionStatus>()

      let signal: AbortSignal | undefined

      const controller =
        createExecutionCancellationController({
          cancelExecution: vi.fn(
            (_executionId, requestSignal) => {
              signal = requestSignal
              return pending.promise
            },
          ),
        })

      const request =
        controller.request(target())

      await vi.advanceTimersByTimeAsync(
        EXECUTION_CANCELLATION_TIMEOUT_MS,
      )

      expect(await request).toBe(false)

      expect(signal?.aborted).toBe(true)

      expect(
        controller.getSnapshot(),
      ).toEqual({
        phase: 'uncertain',
        executionId: EXECUTION_ID,
        failure: 'timeout',
      })
    } finally {
      vi.useRealTimers()
    }
  })

  it('ignores a response that arrives after request timeout', async () => {
    vi.useFakeTimers()

    try {
      const pending = deferred<ExecutionStatus>()

      const controller =
        createExecutionCancellationController(
          {
            cancelExecution: vi.fn(
              () => pending.promise,
            ),
          },
          100,
        )

      const request =
        controller.request(target())

      await vi.advanceTimersByTimeAsync(100)

      expect(await request).toBe(false)

      const uncertain =
        controller.getSnapshot()

      pending.resolve(
        status('CANCELLED', EXECUTION_ID, 2),
      )

      await Promise.resolve()

      expect(
        controller.getSnapshot(),
      ).toBe(uncertain)
    } finally {
      vi.useRealTimers()
    }
  })

  it('rejects a response belonging to another execution', async () => {
    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () =>
            status(
              'CANCELLED',
              OTHER_EXECUTION_ID,
              2,
            ),
        ),
      })

    expect(
      await controller.request(target()),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'uncertain',
      failure: 'inconsistent-response',
    })
  })

  it('rejects cancellation responses that regress accepted state evidence', async () => {
    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () =>
            status(
              'STOPPING',
              EXECUTION_ID,
              2,
            ),
        ),
      })

    expect(
      await controller.request(
        target(
          status('RUNNING', EXECUTION_ID, 3),
        ),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'uncertain',
      failure: 'inconsistent-response',
    })
  })

  it('does not interpret an unchanged cancellable state as acknowledgement', async () => {
    const controller =
      createExecutionCancellationController({
        cancelExecution: vi.fn(
          async () =>
            status('RUNNING', EXECUTION_ID, 4),
        ),
      })

    expect(
      await controller.request(
        target(
          status('RUNNING', EXECUTION_ID, 3),
        ),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'uncertain',
      failure: 'inconsistent-response',
    })
  })
})

describe('Cancellation execution identity isolation', () => {
  it('allows cancellation of a subsequently admitted execution', async () => {
    const cancelExecution = vi.fn()
      .mockResolvedValueOnce(
        status('CANCELLED', EXECUTION_ID, 2),
      )
      .mockResolvedValueOnce(
        status(
          'CANCELLED',
          OTHER_EXECUTION_ID,
          2,
        ),
      )

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    expect(
      await controller.request(target()),
    ).toBe(true)

    expect(
      await controller.request(
        target(
          status(
            'QUEUED',
            OTHER_EXECUTION_ID,
          ),
          OTHER_EXECUTION_ID,
        ),
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'acknowledged',
      executionId: OTHER_EXECUTION_ID,
    })
  })

  it('ignores an old response after a new cancellation identity is established', async () => {
    const oldResponse =
      deferred<ExecutionStatus>()

    const newResponse =
      deferred<ExecutionStatus>()

    const cancelExecution = vi.fn()
      .mockReturnValueOnce(oldResponse.promise)
      .mockReturnValueOnce(newResponse.promise)

    const controller =
      createExecutionCancellationController({
        cancelExecution,
      })

    const oldRequest =
      controller.request(target())

    const newRequest =
      controller.request(
        target(
          status(
            'QUEUED',
            OTHER_EXECUTION_ID,
          ),
          OTHER_EXECUTION_ID,
        ),
      )

    oldResponse.resolve(
      status('CANCELLED', EXECUTION_ID, 2),
    )

    expect(await oldRequest).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'requesting',
      executionId: OTHER_EXECUTION_ID,
    })

    newResponse.resolve(
      status(
        'CANCELLED',
        OTHER_EXECUTION_ID,
        2,
      ),
    )

    expect(await newRequest).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'acknowledged',
      executionId: OTHER_EXECUTION_ID,
    })
  })
})

describe('Cancellation presentation', () => {
  it('reports later authoritative observation instead of assuming cancellation outcome', () => {
    const cancellation: ExecutionCancellationState = {
      phase: 'acknowledged',
      executionId: EXECUTION_ID,
      status: status(
        'STOPPING',
        EXECUTION_ID,
        3,
      ),
    }

    const description =
      describeExecutionCancellation(
        cancellation,
        EXECUTION_ID,
        status(
          'CANCELLED',
          EXECUTION_ID,
          4,
        ),
      )

    expect(description).toContain(
      'Cancellation endpoint returned STOPPING',
    )

    expect(description).toContain(
      'Latest observed state: CANCELLED',
    )
  })

  it('blocks retry when independent observation establishes a stopping or completed state', () => {
    const cancellation: ExecutionCancellationState = {
      phase: 'uncertain',
      executionId: EXECUTION_ID,
      failure: 'transport',
    }

    const observed =
      status('CANCELLED', EXECUTION_ID, 2)

    expect(
      executionCancellationBlockReason(
        target(observed),
        cancellation,
      ),
    ).not.toBeNull()

    expect(
      describeExecutionCancellation(
        cancellation,
        EXECUTION_ID,
        observed,
      ),
    ).toContain(
      'No additional Stop request is available',
    )
  })

  it('does not display previous execution cancellation messages', () => {
    const cancellation: ExecutionCancellationState = {
      phase: 'acknowledged',
      executionId: EXECUTION_ID,
      status: status(
        'CANCELLED',
        EXECUTION_ID,
        2,
      ),
    }

    expect(
      describeExecutionCancellation(
        cancellation,
        OTHER_EXECUTION_ID,
        status(
          'RUNNING',
          OTHER_EXECUTION_ID,
        ),
      ),
    ).toBeNull()
  })
})
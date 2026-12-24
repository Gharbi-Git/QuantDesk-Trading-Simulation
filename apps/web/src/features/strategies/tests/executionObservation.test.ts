
import {
  afterEach,
  beforeEach,
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createExecutionObserver,
  describeExecutionObservation,
} from '../types/executionObservation'

import type {
  ExecutionObservationApi,
} from '../types/executionObservation'

import {
  createExecutionSubmissionController,
  executionSubmissionBlockReason,
} from '../types/executionSubmission'

import type {
  ExecutionSubmissionApi,
} from '../types/executionSubmission'

import {
  createScriptExecutionSubmission,
} from '../api/researchExecutionContracts'

import {
  ResearchExecutionApiError,
} from '../api/researchExecutionApi'

import type {
  ExecutionReceipt,
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import type {
  ExecutionEvent,
  ExecutionEventPage,
} from '../api/researchExecutionEvidence'

import type {
  CommittedExecutionTarget,
} from '../types/serverExecutionTarget'

// ============================================================
// 1. Test fixtures
// ============================================================

const ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER =
  '22222222-2222-4222-8222-222222222222'

const RESULT =
  '33333333-3333-4333-8333-333333333333'

const NOW =
  '2026-12-14T12:00:00Z'

const receipt: ExecutionReceipt = {
  contractVersion: '1.0',
  executionId: ID,
  state: 'QUEUED',
  submittedAt: NOW,
}

const queued: ExecutionStatus = {
  ...receipt,
  stateRevision: 1,
  stateChangedAt: NOW,
  latestEventSequence: 1,
}

const terminal: ExecutionStatus = {
  ...queued,
  state: 'CANCELLED',
  stateRevision: 2,
  latestEventSequence: 3,
  resultId: RESULT,
  completedAt: NOW,
  stopReason: 'USER_CANCELLED',
  stopRequestedAt: NOW,
}

function envelope(sequence: number) {
  return {
    contractVersion: '1.0' as const,
    executionId: ID,
    eventSequence: sequence,
    occurredAt: NOW,
  }
}

const initial: ExecutionEvent = {
  ...envelope(1),
  type: 'STATE_CHANGED',
  payload: {
    state: 'QUEUED',
    stateRevision: 1,
  },
}

function resultEvent(
  sequence: number,
): ExecutionEvent {
  return {
    ...envelope(sequence),
    type: 'RESULT_AVAILABLE',
    payload: {
      resultId: RESULT,
    },
  }
}

function completion(
  sequence: number,
): ExecutionEvent {
  return {
    ...envelope(sequence),
    type: 'EXECUTION_COMPLETED',
    payload: {
      state: 'CANCELLED',
      stateRevision: 2,
      resultId: RESULT,
      completedAt: NOW,
    },
  }
}

function page(
  events: ExecutionEvent[],
  after = 0,
  latest = after + events.length,
): ExecutionEventPage {
  return {
    contractVersion: '1.0',
    executionId: ID,
    events,
    earliestAvailableSequence: 1,
    latestSequence: latest,
    nextAfterSequence: after + events.length,
    hasMore: after + events.length < latest,
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void

  const promise = new Promise<T>(r => {
    resolve = r
  })

  return {
    promise,
    resolve,
  }
}

const observers: Array<
  ReturnType<typeof createExecutionObserver>
> = []

function setup() {
  const getExecutionStatus =
    vi.fn<ExecutionObservationApi['getExecutionStatus']>()

  const getExecutionEvents =
    vi.fn<ExecutionObservationApi['getExecutionEvents']>()

  const observer =
    createExecutionObserver({
      getExecutionStatus,
      getExecutionEvents,
    })

  observers.push(observer)

  return {
    observer,
    getExecutionStatus,
    getExecutionEvents,
  }
}

const tick = (ms = 0) =>
  vi.advanceTimersByTimeAsync(ms)

beforeEach(() => {
  vi.useFakeTimers()
})

afterEach(() => {
  for (const observer of observers.splice(0)) {
    observer.pause()
  }

  vi.clearAllTimers()
  vi.useRealTimers()
})

// ============================================================
// 2. Lifecycle and ordered observation
// ============================================================

describe('Execution lifecycle observation', () => {
  it('does not poll without admission', () => {
    const {
      observer,
      getExecutionStatus,
    } = setup()

    expect(
      observer.getSnapshot().phase,
    ).toBe('idle')

    expect(getExecutionStatus)
      .not.toHaveBeenCalled()
  })

  it('observes server status and the first event from cursor zero', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValue(queued)

    getExecutionEvents.mockResolvedValue(
      page([initial]),
    )

    observer.observe(receipt)

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'observing',
      status: queued,
      afterSequence: 1,
    })

    expect(getExecutionEvents)
      .toHaveBeenCalledExactlyOnceWith(
        ID,
        {
          afterSequence: 0,
          limit: 16,
        },
        expect.any(AbortSignal),
      )

    await tick(1000)

    expect(getExecutionStatus)
      .toHaveBeenCalledTimes(2)

    expect(getExecutionEvents)
      .toHaveBeenCalledTimes(1)
  })

  it('does not overlap slow requests or duplicate observe calls', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    const pending =
      deferred<ExecutionStatus>()

    getExecutionStatus.mockReturnValue(
      pending.promise,
    )

    getExecutionEvents.mockResolvedValue(
      page([initial]),
    )

    observer.observe(receipt)
    observer.observe(receipt)

    await tick(5000)

    expect(getExecutionStatus)
      .toHaveBeenCalledTimes(1)

    pending.resolve(queued)

    await tick()

    expect(
      observer.getSnapshot().afterSequence,
    ).toBe(1)
  })

  it('drains multiple event pages in order before settlement', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    const events: ExecutionEvent[] = [
      initial,

      {
        ...envelope(2),
        type: 'STATE_CHANGED',
        payload: {
          state: 'PREPARING',
          stateRevision: 2,
        },
      },

      {
        ...envelope(3),
        type: 'STATE_CHANGED',
        payload: {
          state: 'RUNNING',
          stateRevision: 3,
        },
      },

      {
        ...envelope(4),
        type: 'STATE_CHANGED',
        payload: {
          state: 'FINALIZING',
          stateRevision: 4,
        },
      },

      ...Array.from(
        { length: 12 },
        (_, i): ExecutionEvent => ({
          ...envelope(i + 5),
          type: 'STDOUT',
          payload: {
            text: `line ${i}`,
          },
        }),
      ),

      resultEvent(17),

      {
        ...envelope(18),
        type: 'EXECUTION_COMPLETED',
        payload: {
          state: 'SUCCEEDED',
          stateRevision: 5,
          resultId: RESULT,
          completedAt: NOW,
        },
      },
    ]

    const success: ExecutionStatus = {
      ...queued,
      state: 'SUCCEEDED',
      stateRevision: 5,
      latestEventSequence: 18,
      startedAt: NOW,
      completedAt: NOW,
      resultId: RESULT,
    }

    const finalPage =
      deferred<ExecutionEventPage>()

    getExecutionStatus.mockResolvedValue(success)

    getExecutionEvents
      .mockResolvedValueOnce(
        page(events.slice(0, 16), 0, 18),
      )
      .mockReturnValueOnce(finalPage.promise)

    observer.observe(receipt)

    await tick(10)

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'observing',
      afterSequence: 16,
    })

    finalPage.resolve(
      page(events.slice(16), 16, 18),
    )

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'settled',
      afterSequence: 18,
      events,
    })

    expect(
      getExecutionEvents.mock.calls.map(
        call => call[1]?.afterSequence,
      ),
    ).toEqual([0, 16])

    await tick(10000)

    expect(getExecutionStatus)
      .toHaveBeenCalledTimes(2)
  })

  it('does not settle from a completion event ahead of the status read', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus
      .mockResolvedValueOnce(queued)
      .mockResolvedValueOnce(terminal)

    getExecutionEvents.mockResolvedValueOnce(
      page([
        initial,
        resultEvent(2),
        completion(3),
      ]),
    )

    observer.observe(receipt)

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'observing',
      status: queued,
      afterSequence: 3,
    })

    await tick(1000)

    expect(
      observer.getSnapshot().phase,
    ).toBe('settled')
  })

  it('rejects state revision regression without replacing accepted status', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    const preparing: ExecutionStatus = {
      ...queued,
      state: 'PREPARING',
      stateRevision: 2,
      latestEventSequence: 2,
    }

    getExecutionStatus
      .mockResolvedValueOnce(preparing)
      .mockResolvedValueOnce({
        ...queued,
        latestEventSequence: 2,
      })

    getExecutionEvents.mockResolvedValueOnce(
      page([
        initial,
        {
          ...envelope(2),
          type: 'STATE_CHANGED',
          payload: {
            state: 'PREPARING',
            stateRevision: 2,
          },
        },
      ]),
    )

    observer.observe(receipt)

    await tick()
    await tick(1000)

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'retrying',
      status: preparing,
      error: 'Server state revision regressed.',
    })
  })

  it('rejects a non-contiguous event page without advancing cursor', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValue(queued)

    getExecutionEvents.mockResolvedValue(
      page([
        {
          ...initial,
          eventSequence: 2,
        },
      ]),
    )

    observer.observe(receipt)

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'retrying',
      afterSequence: 0,
      events: [],
    })
  })

  it('rejects inconsistent final result identity', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValue({
      ...terminal,
      resultId: OTHER,
    })

    getExecutionEvents.mockResolvedValue(
      page([
        initial,
        resultEvent(2),
        completion(3),
      ]),
    )

    observer.observe(receipt)

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'retrying',
      afterSequence: 0,
      error:
        'Terminal status and completion evidence disagree.',
    })
  })

  // ==========================================================
  // 3. Observation interruption and recovery
  // ==========================================================

  it('backs off, pauses after repeated errors and retries from accepted cursor', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus
      .mockResolvedValueOnce(queued)
      .mockResolvedValue(terminal)

    getExecutionEvents
      .mockResolvedValueOnce(page([initial]))
      .mockRejectedValue(
        new Error('Connection lost'),
      )

    observer.observe(receipt)

    await tick()

    await tick(
      1000 + 1000 + 2000 + 4000,
    )

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'paused',
      afterSequence: 1,
      consecutiveFailures: 4,
    })

    expect(
      describeExecutionObservation(
        observer.getSnapshot(),
      ),
    ).toContain('last known state only')

    getExecutionEvents.mockResolvedValue(
      page([
        resultEvent(2),
        completion(3),
      ], 1, 3),
    )

    expect(observer.retry()).toBe(true)
    expect(observer.retry()).toBe(false)

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'settled',
      afterSequence: 3,
      consecutiveFailures: 0,
    })

    expect(
      getExecutionEvents.mock.calls.at(-1)?.[1]
        ?.afterSequence,
    ).toBe(1)
  })

  it('pauses immediately on authorization failure', async () => {
    const {
      observer,
      getExecutionStatus,
    } = setup()

    getExecutionStatus.mockRejectedValue(
      new ResearchExecutionApiError(
        401,
        'AUTHENTICATION_REQUIRED',
        'Session expired',
      ),
    )

    observer.observe(receipt)

    await tick()
    await tick(10000)

    expect(
      observer.getSnapshot().phase,
    ).toBe('paused')

    expect(getExecutionStatus)
      .toHaveBeenCalledTimes(1)
  })

  it('aborts a stalled request and schedules recovery', async () => {
    const {
      observer,
      getExecutionStatus,
    } = setup()

    getExecutionStatus.mockImplementation(
      (_id, signal) =>
        new Promise<ExecutionStatus>(
          (_resolve, reject) => {
            signal?.addEventListener(
              'abort',
              () => reject(signal.reason),
              { once: true },
            )
          },
        ),
    )

    observer.observe(receipt)

    await tick(15000)

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'retrying',
      error: 'Observation request timed out.',
    })
  })

  it('ignores a late response after observer cleanup', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    const pending =
      deferred<ExecutionStatus>()

    getExecutionStatus.mockReturnValueOnce(
      pending.promise,
    )

    observer.observe(receipt)

    const signal =
      getExecutionStatus.mock.calls[0][1]

    observer.pause()

    expect(signal?.aborted).toBe(true)

    pending.resolve(queued)

    await tick(10000)

    expect(
      observer.getSnapshot().status,
    ).toBeNull()

    expect(getExecutionEvents)
      .not.toHaveBeenCalled()
  })

  it('resumes the same receipt without replaying accepted events', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus
      .mockResolvedValueOnce(queued)
      .mockResolvedValueOnce(terminal)

    getExecutionEvents
      .mockResolvedValueOnce(
        page([initial]),
      )
      .mockResolvedValueOnce(
        page([
          resultEvent(2),
          completion(3),
        ], 1, 3),
      )

    observer.observe(receipt)

    await tick()

    observer.pause()

    observer.observe(receipt)

    await tick()

    expect(
      observer.getSnapshot().phase,
    ).toBe('settled')

    expect(
      getExecutionEvents.mock.calls.map(
        call => call[1]?.afterSequence,
      ),
    ).toEqual([0, 1])
  })

  it('clears evidence when a new execution identity is observed', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValueOnce(
      queued,
    )

    getExecutionEvents.mockResolvedValueOnce(
      page([initial]),
    )

    observer.observe(receipt)

    await tick()

    getExecutionStatus.mockReturnValueOnce(
      new Promise<ExecutionStatus>(() => {}),
    )

    observer.observe({
      ...receipt,
      executionId: OTHER,
    })

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      receipt: {
        executionId: OTHER,
      },
      afterSequence: 0,
      events: [],
      status: null,
    })

    observer.clear()

    expect(
      observer.getSnapshot().phase,
    ).toBe('idle')
  })
})

// ============================================================
// 4. Terminal admission lock release
// ============================================================

function target(): CommittedExecutionTarget {
  return {
    kind: 'run-file',
    projectId: ID,
    revisionId: OTHER,
    revisionNumber: 1,
    archiveDigest: `sha256:${'a'.repeat(64)}`,
    entryPointFileId: 'main',
    entryPointPath: 'main.py',
    configurationId: null,
    configurationVersion: null,
    configurationName: null,
    submission: createScriptExecutionSubmission(
      ID,
      OTHER,
      'main',
    ),
  }
}

describe('Terminal admission lock release', () => {
  it('does not unlock on active or unrelated status', async () => {
    const controller =
      createExecutionSubmissionController({
        api: {
          submitExecution: async () => receipt,
        },
        createKey: () => 'test-key',
      })

    await controller.start(target())

    expect(
      controller.settle(queued),
    ).toBe(false)

    expect(
      controller.settle({
        ...terminal,
        executionId: OTHER,
      }),
    ).toBe(false)

    expect(
      controller.settle({
        ...terminal,
        resultId: undefined,
      }),
    ).toBe(false)

    expect(
      executionSubmissionBlockReason(
        controller.getSnapshot(),
      ),
    ).not.toBeNull()
  })

  it('releases after confirmed terminal status and creates a new key on the next Run', async () => {
    const submitExecution =
      vi.fn<ExecutionSubmissionApi['submitExecution']>()
        .mockResolvedValueOnce(receipt)
        .mockResolvedValueOnce({
          ...receipt,
          executionId: OTHER,
        })

    const createKey =
      vi.fn<() => string>()
        .mockReturnValueOnce('run-one')
        .mockReturnValueOnce('run-two')

    const controller =
      createExecutionSubmissionController({
        api: {
          submitExecution,
        },
        createKey,
      })

    await controller.start(target())

    expect(
      controller.settle(terminal),
    ).toBe(true)

    expect(
      controller.settle(terminal),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'settled',
      status: terminal,
    })

    expect(
      executionSubmissionBlockReason(
        controller.getSnapshot(),
      ),
    ).toBeNull()

    await controller.start(target())

    expect(
      submitExecution.mock.calls.map(
        call => call[1],
      ),
    ).toEqual([
      'run-one',
      'run-two',
    ])

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'admitted',
      receipt: {
        executionId: OTHER,
      },
    })
  })
})

// ============================================================
// 5. Recovered execution admission and observation
// ============================================================

function recoveredTarget(
  status: ExecutionStatus = queued,
) {
  return {
    projectId: ID,
    revisionId: OTHER,
    entryPointFileId: 'main',
    entryPointPath: 'main.py',
    status,
  }
}


function recoverySubmissionSetup() {
  const submitExecution =
    vi.fn<ExecutionSubmissionApi['submitExecution']>()

  const createKey =
    vi.fn(() => 'unexpected-recovery-key')

  const controller =
    createExecutionSubmissionController({
      api: {
        submitExecution,
      },
      createKey,
    })

  return {
    controller,
    submitExecution,
    createKey,
  }
}


describe('Recovered execution admission', () => {
  it('recovers an execution without submitting or creating an idempotency key', () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = recoverySubmissionSetup()

    expect(
      controller.recover(recoveredTarget()),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'recovered',
      recoveryTarget: {
        projectId: ID,
        revisionId: OTHER,
        status: queued,
      },
    })

    expect(
      controller.getSnapshot(),
    ).not.toHaveProperty('receipt')

    expect(
      controller.getSnapshot(),
    ).not.toHaveProperty('intent')

    expect(submitExecution)
      .not.toHaveBeenCalled()

    expect(createKey)
      .not.toHaveBeenCalled()
  })

  it('preserves the recovered execution snapshot independently', () => {
    const {
      controller,
    } = recoverySubmissionSetup()

    const discovered =
      recoveredTarget()

    controller.recover(discovered)

    discovered.entryPointPath = 'changed.py'

    const state =
      controller.getSnapshot()

    expect(state).toMatchObject({
      phase: 'recovered',
      recoveryTarget: {
        entryPointPath: 'main.py',
      },
    })
  })

  it('blocks new submissions and admission retries while recovering', async () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = recoverySubmissionSetup()

    controller.recover(recoveredTarget())

    expect(
      executionSubmissionBlockReason(
        controller.getSnapshot(),
      ),
    ).not.toBeNull()

    expect(
      await controller.start(target()),
    ).toBe(false)

    expect(
      await controller.retry(),
    ).toBe(false)

    expect(submitExecution)
      .not.toHaveBeenCalled()

    expect(createKey)
      .not.toHaveBeenCalled()
  })

  it('rejects terminal executions as active recovery candidates', () => {
    const {
      controller,
    } = recoverySubmissionSetup()

    expect(
      controller.recover(
        recoveredTarget(terminal),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().phase,
    ).toBe('idle')
  })

  it('does not replace an existing admitted execution', async () => {
    const {
      controller,
      submitExecution,
    } = recoverySubmissionSetup()

    submitExecution.mockResolvedValue(receipt)

    await controller.start(target())

    expect(
      controller.recover(
        recoveredTarget({
          ...queued,
          executionId: OTHER,
        }),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().phase,
    ).toBe('admitted')
  })

  it('does not replace an unresolved admission', async () => {
    const {
      controller,
      submitExecution,
    } = recoverySubmissionSetup()

    submitExecution.mockRejectedValue(
      new Error('Connection interrupted'),
    )

    await controller.start(target())

    expect(
      controller.getSnapshot().phase,
    ).toBe('uncertain')

    expect(
      controller.recover(recoveredTarget()),
    ).toBe(false)

    expect(
      controller.getSnapshot().phase,
    ).toBe('uncertain')
  })

  it('rejects unrelated and regressed terminal status', () => {
    const {
      controller,
    } = recoverySubmissionSetup()

    controller.recover(recoveredTarget())

    expect(
      controller.settle({
        ...terminal,
        executionId: OTHER,
      }),
    ).toBe(false)

    expect(
      controller.settle({
        ...terminal,
        stateRevision: queued.stateRevision,
      }),
    ).toBe(false)

    expect(
      controller.settle(queued),
    ).toBe(false)

    expect(
      controller.getSnapshot().phase,
    ).toBe('recovered')
  })

  it('does not reopen an execution already confirmed as settled', () => {
    const {
      controller,
    } = recoverySubmissionSetup()

    controller.recover(recoveredTarget())

    expect(
      controller.settle(terminal),
    ).toBe(true)

    expect(
      controller.getSnapshot().phase,
    ).toBe('recovered-settled')

    expect(
      controller.recover(recoveredTarget()),
    ).toBe(false)

    expect(
      executionSubmissionBlockReason(
        controller.getSnapshot(),
      ),
    ).toBeNull()
  })
})


describe('Recovered execution observation', () => {
  it('replays recovered execution events from cursor zero', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValue(queued)

    getExecutionEvents.mockResolvedValue(
      page([initial]),
    )

    observer.observeRecovered(queued)

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'observing',
      receipt: null,
      recoveredFrom: queued,
      status: queued,
      afterSequence: 1,
      events: [initial],
    })

    expect(getExecutionEvents)
      .toHaveBeenCalledExactlyOnceWith(
        ID,
        {
          afterSequence: 0,
          limit: 16,
        },
        expect.any(AbortSignal),
      )
  })

  it('rejects status revision regression relative to the discovery snapshot', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValue(queued)

    observer.observeRecovered({
      ...queued,
      stateRevision: queued.stateRevision + 1,
    })

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'retrying',
      error: 'Server state revision regressed.',
    })

    expect(getExecutionEvents)
      .not.toHaveBeenCalled()
  })

  it('rejects event watermark regression relative to discovery', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValue(queued)

    observer.observeRecovered({
      ...queued,
      latestEventSequence:
        queued.latestEventSequence + 1,
    })

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'retrying',
      error: 'Server event watermark regressed.',
    })

    expect(getExecutionEvents)
      .not.toHaveBeenCalled()
  })

  it('rejects status belonging to another execution', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus.mockResolvedValue({
      ...queued,
      executionId: OTHER,
    })

    observer.observeRecovered(queued)

    await tick()

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      phase: 'retrying',
      error: 'Status identity mismatch.',
    })

    expect(getExecutionEvents)
      .not.toHaveBeenCalled()
  })

  it('resumes recovery without replaying accepted events', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus
      .mockResolvedValueOnce(queued)
      .mockResolvedValueOnce(terminal)

    getExecutionEvents
      .mockResolvedValueOnce(
        page([initial]),
      )
      .mockResolvedValueOnce(
        page([
          resultEvent(2),
          completion(3),
        ], 1, 3),
      )

    observer.observeRecovered(queued)

    await tick()

    observer.pause()

    observer.observeRecovered(queued)

    await tick()

    expect(
      observer.getSnapshot().phase,
    ).toBe('settled')

    expect(
      getExecutionEvents.mock.calls.map(
        call => call[1]?.afterSequence,
      ),
    ).toEqual([0, 1])
  })

  it('clears recovered evidence when attaching to a newly admitted execution', async () => {
    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    getExecutionStatus
      .mockResolvedValueOnce(queued)

    getExecutionEvents
      .mockResolvedValueOnce(
        page([initial]),
      )

    observer.observeRecovered(queued)

    await tick()

    getExecutionStatus.mockReturnValueOnce(
      new Promise<ExecutionStatus>(() => {}),
    )

    observer.observe({
      ...receipt,
      executionId: OTHER,
    })

    expect(
      observer.getSnapshot(),
    ).toMatchObject({
      receipt: {
        executionId: OTHER,
      },
      recoveredFrom: null,
      status: null,
      events: [],
      afterSequence: 0,
    })
  })

  it('settles an execution that completed between discovery and reattachment', async () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = recoverySubmissionSetup()

    const {
      observer,
      getExecutionStatus,
      getExecutionEvents,
    } = setup()

    controller.recover(recoveredTarget())

    getExecutionStatus
      .mockResolvedValue(terminal)

    getExecutionEvents
      .mockResolvedValue(
        page([
          initial,
          resultEvent(2),
          completion(3),
        ]),
      )

    observer.observeRecovered(queued)

    await tick()

    const observation =
      observer.getSnapshot()

    expect(observation.phase)
      .toBe('settled')

    expect(observation.receipt)
      .toBeNull()

    expect(observation.status)
      .toEqual(terminal)

    expect(observation.afterSequence)
      .toBe(3)

    if (!observation.status) {
      throw new Error(
        'Expected confirmed terminal status.',
      )
    }

    expect(
      controller.settle(observation.status),
    ).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'recovered-settled',
      recoveryTarget: recoveredTarget(),
      status: terminal,
    })

    expect(
      executionSubmissionBlockReason(
        controller.getSnapshot(),
      ),
    ).toBeNull()

    expect(submitExecution)
      .not.toHaveBeenCalled()

    expect(createKey)
      .not.toHaveBeenCalled()
  })
})

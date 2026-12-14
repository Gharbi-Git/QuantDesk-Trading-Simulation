
import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createExecutionSubmissionController,
  describeExecutionSubmission,
  executionSubmissionBlockReason,
  isAdmissionUnresolved,
} from '../types/executionSubmission'

import {
  createScriptExecutionSubmission,
} from '../api/researchExecutionContracts'

import {
  ResearchExecutionApiError,
} from '../api/researchExecutionApi'

import type {
  ExecutionReceipt,
} from '../api/researchExecutionContracts'

import type {
  CommittedExecutionTarget,
} from '../types/serverExecutionTarget'

import type {
  ExecutionSubmissionApi,
} from '../types/executionSubmission'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const EXECUTION_ID =
  '33333333-3333-4333-8333-333333333333'

const NOW =
  '2026-12-14T12:00:00Z'

const RECEIPT: ExecutionReceipt = {
  contractVersion: '1.0',

  executionId: EXECUTION_ID,

  state: 'QUEUED',

  submittedAt: NOW,
}

function createTarget():
  CommittedExecutionTarget {
  return {
    kind: 'run-file',

    projectId: PROJECT_ID,

    revisionId: REVISION_ID,

    revisionNumber: 5,

    archiveDigest:
      `sha256:${'a'.repeat(64)}`,

    entryPointFileId: 'pricing',

    entryPointPath: 'src/pricing.py',

    configurationId: null,

    configurationVersion: null,

    configurationName: null,

    submission:
      createScriptExecutionSubmission(
        PROJECT_ID,
        REVISION_ID,
        'pricing',
      ),
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void

  let reject!: (reason?: unknown) => void

  const promise = new Promise<T>(
    (resolvePromise, rejectPromise) => {
      resolve = resolvePromise

      reject = rejectPromise
    },
  )

  return {
    promise,
    resolve,
    reject,
  }
}

function setup() {
  const submitExecution =
    vi.fn<
      ExecutionSubmissionApi['submitExecution']
    >()

  let keyNumber = 0

  const createKey = vi.fn(
    () => `execution-request-${++keyNumber}`,
  )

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

// ============================================================
// 2. Admission state and duplicate protection
// ============================================================

describe('Execution submission admission', () => {
  it('starts idle without making network requests', () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = setup()

    expect(
      controller.getSnapshot(),
    ).toEqual({
      phase: 'idle',
    })

    expect(submitExecution)
      .not.toHaveBeenCalled()

    expect(createKey)
      .not.toHaveBeenCalled()
  })

  it('submits the exact committed target', async () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = setup()

    const target = createTarget()

    submitExecution.mockResolvedValueOnce(
      RECEIPT,
    )

    await expect(
      controller.start(target),
    ).resolves.toBe(true)

    expect(submitExecution)
      .toHaveBeenCalledExactlyOnceWith(
        target.submission,
        'execution-request-1',
      )

    expect(createKey)
      .toHaveBeenCalledTimes(1)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'admitted',

      receipt: RECEIPT,

      attempt: 1,
    })
  })

  it('locks submission synchronously before the response arrives', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    const pending =
      deferred<ExecutionReceipt>()

    submitExecution.mockReturnValueOnce(
      pending.promise,
    )

    const operation =
      controller.start(createTarget())

    expect(
      controller.getSnapshot().phase,
    ).toBe('submitting')

    expect(
      isAdmissionUnresolved(
        controller.getSnapshot(),
      ),
    ).toBe(true)

    pending.resolve(RECEIPT)

    await operation

    expect(
      controller.getSnapshot().phase,
    ).toBe('admitted')
  })

  it('rejects competing Run actions while submission is pending', async () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = setup()

    const pending =
      deferred<ExecutionReceipt>()

    submitExecution.mockReturnValueOnce(
      pending.promise,
    )

    const first =
      controller.start(createTarget())

    await expect(
      controller.start(createTarget()),
    ).resolves.toBe(false)

    await expect(
      controller.start(createTarget()),
    ).resolves.toBe(false)

    expect(submitExecution)
      .toHaveBeenCalledTimes(1)

    expect(createKey)
      .toHaveBeenCalledTimes(1)

    pending.resolve(RECEIPT)

    await first
  })

  it('blocks another Run after admission until lifecycle integration', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    submitExecution.mockResolvedValueOnce(
      RECEIPT,
    )

    await controller.start(createTarget())

    expect(
      executionSubmissionBlockReason(
        controller.getSnapshot(),
      ),
    ).not.toBeNull()

    await expect(
      controller.start(createTarget()),
    ).resolves.toBe(false)

    expect(submitExecution)
      .toHaveBeenCalledTimes(1)
  })

  it('publishes changes to subscribed consumers', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    const phases: string[] = []

    const unsubscribe =
      controller.subscribe(() => {
        phases.push(
          controller.getSnapshot().phase,
        )
      })

    submitExecution.mockResolvedValueOnce(
      RECEIPT,
    )

    await controller.start(createTarget())

    expect(phases).toEqual([
      'submitting',
      'admitted',
    ])

    unsubscribe()
  })
})

// ============================================================
// 3. Known initial admission rejections
// ============================================================

describe('Definitive admission rejection', () => {
  it('preserves a revision conflict as a known rejection', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    submitExecution.mockRejectedValueOnce(
      new ResearchExecutionApiError(
        409,

        'REVISION_CONFLICT',

        'The current revision has changed.',
      ),
    )

    await controller.start(createTarget())

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'rejected',

      message: expect.stringContaining(
        'REVISION_CONFLICT',
      ),
    })

    expect(
      isAdmissionUnresolved(
        controller.getSnapshot(),
      ),
    ).toBe(false)
  })

  it('allows a new logical submission after known rejection', async () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = setup()

    submitExecution
      .mockRejectedValueOnce(
        new ResearchExecutionApiError(
          503,

          'CAPACITY_UNAVAILABLE',

          'Execution queue is full.',

          true,
        ),
      )
      .mockResolvedValueOnce(RECEIPT)

    const target = createTarget()

    await controller.start(target)

    await controller.start(target)

    expect(createKey)
      .toHaveBeenCalledTimes(2)

    expect(
      submitExecution.mock.calls.map(
        call => call[1],
      ),
    ).toEqual([
      'execution-request-1',

      'execution-request-2',
    ])

    expect(
      controller.getSnapshot().phase,
    ).toBe('admitted')
  })

  it('does not submit if secure identity creation fails', async () => {
    const submitExecution =
      vi.fn<
        ExecutionSubmissionApi['submitExecution']
      >()

    const controller =
      createExecutionSubmissionController({
        api: {
          submitExecution,
        },

        createKey: () => {
          throw new Error(
            'Secure identity unavailable',
          )
        },
      })

    await controller.start(createTarget())

    expect(
      controller.getSnapshot().phase,
    ).toBe('rejected')

    expect(submitExecution)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 4. Uncertain admission recovery
// ============================================================

describe('Uncertain execution admission', () => {
  it('treats a lost response as uncertain rather than failed execution', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    submitExecution.mockRejectedValueOnce(
      new ResearchExecutionApiError(
        0,

        'NETWORK_ERROR',

        'Connection interrupted.',
      ),
    )

    await controller.start(createTarget())

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'uncertain',

      intent: {
        idempotencyKey:
          'execution-request-1',
      },
    })

    expect(
      isAdmissionUnresolved(
        controller.getSnapshot(),
      ),
    ).toBe(true)
  })

  it('treats malformed successful responses as uncertain admission', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    submitExecution.mockRejectedValueOnce(
      new ResearchExecutionApiError(
        202,

        'INVALID_QEC_WIRE',

        'Invalid admission receipt.',
      ),
    )

    await controller.start(createTarget())

    expect(
      controller.getSnapshot().phase,
    ).toBe('uncertain')
  })

  it('blocks a new target while the original admission is uncertain', async () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = setup()

    submitExecution.mockRejectedValueOnce(
      new TypeError('Lost response'),
    )

    await controller.start(createTarget())

    const differentTarget = createTarget()

    differentTarget.entryPointFileId =
      'another-file'

    differentTarget.submission.entryPointFileId =
      'another-file'

    await expect(
      controller.start(differentTarget),
    ).resolves.toBe(false)

    expect(createKey)
      .toHaveBeenCalledTimes(1)

    expect(submitExecution)
      .toHaveBeenCalledTimes(1)
  })

  it('retries the original request and key after the editor target changes', async () => {
    const {
      controller,
      submitExecution,
      createKey,
    } = setup()

    submitExecution
      .mockRejectedValueOnce(
        new TypeError('Lost response'),
      )
      .mockResolvedValueOnce(RECEIPT)

    const target = createTarget()

    const originalSubmission =
      structuredClone(target.submission)

    await controller.start(target)

    target.entryPointPath =
      'changed.py'

    target.submission.entryPointFileId =
      'changed-file'

    await controller.retry()

    expect(createKey)
      .toHaveBeenCalledTimes(1)

    expect(submitExecution)
      .toHaveBeenCalledTimes(2)

    expect(
      submitExecution.mock.calls[0],
    ).toEqual(
      submitExecution.mock.calls[1],
    )

    expect(
      submitExecution.mock.calls[1][0],
    ).toEqual(originalSubmission)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'admitted',

      attempt: 2,

      intent: {
        target: {
          entryPointPath:
            'src/pricing.py',
        },

        idempotencyKey:
          'execution-request-1',
      },
    })
  })

  it('retains uncertainty after a later admission rejection', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    submitExecution
      .mockRejectedValueOnce(
        new TypeError('Lost response'),
      )
      .mockRejectedValueOnce(
        new ResearchExecutionApiError(
          503,

          'CAPACITY_UNAVAILABLE',

          'Admission temporarily unavailable.',
        ),
      )

    await controller.start(createTarget())

    await controller.retry()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      phase: 'uncertain',

      attempt: 2,

      intent: {
        idempotencyKey:
          'execution-request-1',
      },
    })
  })

  it('blocks overlapping recovery retries', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    const pending =
      deferred<ExecutionReceipt>()

    submitExecution
      .mockRejectedValueOnce(
        new TypeError('Lost response'),
      )
      .mockReturnValueOnce(
        pending.promise,
      )

    await controller.start(createTarget())

    const firstRetry =
      controller.retry()

    await expect(
      controller.retry(),
    ).resolves.toBe(false)

    expect(submitExecution)
      .toHaveBeenCalledTimes(2)

    pending.resolve(RECEIPT)

    await firstRetry
  })

  it('does not retry from idle or admitted states', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    await expect(
      controller.retry(),
    ).resolves.toBe(false)

    submitExecution.mockResolvedValueOnce(
      RECEIPT,
    )

    await controller.start(createTarget())

    await expect(
      controller.retry(),
    ).resolves.toBe(false)

    expect(submitExecution)
      .toHaveBeenCalledTimes(1)
  })

  it('describes admission without claiming the process is running', async () => {
    const {
      controller,
      submitExecution,
    } = setup()

    submitExecution.mockResolvedValueOnce(
      RECEIPT,
    )

    await controller.start(createTarget())

    const message =
      describeExecutionSubmission(
        controller.getSnapshot(),
      )

    expect(message).toContain(EXECUTION_ID)

    expect(message).toContain(
      'Admission receipt: QUEUED',
    )

    expect(message).toContain(
      'Live execution status is not yet observed.',
    )

    expect(message).not.toContain(
      'Execution succeeded',
    )
  })
})

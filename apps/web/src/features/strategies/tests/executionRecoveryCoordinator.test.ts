import {
  afterEach,
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import type {
  ExecutionHistoryResponse,
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import {
  createExecutionRecoveryCoordinator,
} from '../types/executionRecoveryCoordinator'

import {
  createExecutionSubmissionController,
} from '../types/executionSubmission'

import type {
  ExecutionHistoryEntry,
} from '../types/executionHistory'


const PROJECT = 'project-recovery'

const OTHER_PROJECT = 'project-other'

const NOW = '2026-12-22T10:00:00Z'


function entry(
  index: number,
  terminal = false,
): ExecutionHistoryEntry {
  const status: ExecutionStatus = {
    contractVersion: '1.0',

    executionId: 'execution-' + index,

    submittedAt: NOW,
    stateChangedAt: NOW,

    state: terminal
      ? 'SUCCEEDED'
      : 'RUNNING',

    stateRevision: terminal ? 3 : 2,
    latestEventSequence: terminal ? 5 : 2,

    startedAt: NOW,

    ...(terminal
      ? {
          completedAt: NOW,
          resultId: 'result-' + index,
        }
      : {}),
  }

  return {
    status,
    revisionId: 'revision-' + index,
    entryPointFileId: 'file-' + index,
    entryPointPath: 'strategy-' + index + '.py',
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


const cleanup: Array<() => void> = []


afterEach(() => {
  for (const dispose of cleanup.splice(0)) {
    dispose()
  }
})


function setup() {
  const listActiveProjectExecutions =
    vi.fn<ResearchExecutionApiClient['listActiveProjectExecutions']>()

  const submitExecution =
    vi.fn<ResearchExecutionApiClient['submitExecution']>()

  const createKey =
    vi.fn(() => 'unexpected-key')

  const submission =
    createExecutionSubmissionController({
      api: {
        submitExecution,
      },
      createKey,
    })

  const coordinator =
    createExecutionRecoveryCoordinator(
      submission,
      {
        listActiveProjectExecutions,
      },
    )

  function activate(
    projectId: string | null = PROJECT,
  ) {
    const dispose =
      coordinator.activate(projectId)

    cleanup.push(dispose)

    return dispose
  }

  return {
    coordinator,
    submission,
    listActiveProjectExecutions,
    submitExecution,
    createKey,
    activate,
  }
}


describe('Execution recovery coordination', () => {
  it('allows no lookup or Run gate for local projects', () => {
    const {
      coordinator,
      listActiveProjectExecutions,
      activate,
    } = setup()

    activate(null)

    expect(
      coordinator.getSnapshot().phase,
    ).toBe('idle')

    expect(
      coordinator.getRunBlockReason(null),
    ).toBeNull()

    expect(listActiveProjectExecutions)
      .not.toHaveBeenCalled()
  })

  it('blocks Run until a fresh active execution lookup confirms no candidates', async () => {
    const {
      coordinator,
      listActiveProjectExecutions,
      activate,
    } = setup()

    const pending =
      deferred<ExecutionHistoryResponse>()

    listActiveProjectExecutions.mockReturnValue(
      pending.promise,
    )

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).not.toBeNull()

    activate()

    expect(
      coordinator.getSnapshot().phase,
    ).toBe('checking')

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).not.toBeNull()

    pending.resolve([])

    await vi.waitFor(() => {
      expect(
        coordinator.getRunBlockReason(PROJECT),
      ).toBeNull()
    })

       expect(listActiveProjectExecutions).toHaveBeenCalledExactlyOnceWith(
      PROJECT,
      expect.any(AbortSignal),
    )
  })

  it('automatically attaches a sole active candidate without admission', async () => {
    const {
      coordinator,
      submission,
      listActiveProjectExecutions,
      submitExecution,
      createKey,
      activate,
    } = setup()

       listActiveProjectExecutions.mockResolvedValue([
      entry(2),
    ])

    activate()

    await vi.waitFor(() => {
      expect(
        submission.getSnapshot(),
      ).toMatchObject({
        phase: 'recovered',
        recoveryTarget: {
          projectId: PROJECT,
          status: {
            executionId: 'execution-2',
          },
        },
      })
    })

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).not.toBeNull()

    expect(submitExecution)
      .not.toHaveBeenCalled()

    expect(createKey)
      .not.toHaveBeenCalled()
  })

  it('requires explicit selection when multiple executions are discovered', async () => {
    const {
      coordinator,
      submission,
      listActiveProjectExecutions,
      activate,
    } = setup()

    listActiveProjectExecutions.mockResolvedValue([
      entry(1),
      entry(2),
    ])

    activate()

    await vi.waitFor(() => {
      expect(
        coordinator.getSnapshot().phase,
      ).toBe('ready')
    })

    expect(
      submission.getSnapshot().phase,
    ).toBe('idle')

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).not.toBeNull()

    expect(
      coordinator.select('unknown'),
    ).toBe(false)

    expect(
      coordinator.select('execution-2'),
    ).toBe(true)

    expect(
      submission.getSnapshot(),
    ).toMatchObject({
      phase: 'recovered',
      recoveryTarget: {
        status: {
          executionId: 'execution-2',
        },
      },
    })

    expect(
      coordinator.select('execution-1'),
    ).toBe(false)
  })

  it('accepts exactly 200 active executions as a complete set', async () => {
    const {
      coordinator,
      submission,
      listActiveProjectExecutions,
      activate,
    } = setup()

    listActiveProjectExecutions.mockResolvedValue(
      Array.from({ length: 200 }, (_, index) => entry(index)),
    )

    activate()

    await vi.waitFor(() => {
      expect(coordinator.getSnapshot()).toMatchObject({
        phase: 'ready',
        coverage: 'not-truncated',
        suggestedExecutionId: null,
      })
    })

    const state = coordinator.getSnapshot()

    if (state.phase !== 'ready') {
      throw new Error('Expected completed discovery')
    }

    expect(state.candidates).toHaveLength(200)
    expect(submission.getSnapshot().phase).toBe('idle')
    expect(coordinator.getRunBlockReason(PROJECT)).not.toBeNull()
    expect(coordinator.select('execution-199')).toBe(true)
  })

  it.each([
    {
      label: 'terminal entry',
      entries: [entry(1, true), entry(2)],
    },
    {
      label: 'duplicate identities',
      entries: [entry(1), entry(1)],
    },
    {
      label: 'oversized set',
      entries: Array.from(
        { length: 201 },
        (_, index) => entry(index),
      ),
    },
  ])('fails closed for an invalid active set: $label', async ({
    entries,
  }) => {
    const {
      coordinator,
      submission,
      listActiveProjectExecutions,
      activate,
    } = setup()

    listActiveProjectExecutions.mockResolvedValue(entries)

    activate()

    await vi.waitFor(() => {
      expect(coordinator.getSnapshot()).toMatchObject({
        phase: 'unavailable',
        projectId: PROJECT,
        reason: 'transport',
      })
    })

    expect(submission.getSnapshot().phase).toBe('idle')
    expect(coordinator.getRunBlockReason(PROJECT)).not.toBeNull()
    expect(coordinator.select('execution-1')).toBe(false)
  })

  it('keeps Run blocked after discovery failure and permits a fresh retry', async () => {
    const {
      coordinator,
      listActiveProjectExecutions,
      activate,
    } = setup()

    listActiveProjectExecutions
      .mockRejectedValueOnce(
        new Error('Offline'),
      )
      .mockResolvedValueOnce([])

    activate()

    await vi.waitFor(() => {
      expect(
        coordinator.getSnapshot().phase,
      ).toBe('unavailable')
    })

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).not.toBeNull()

    await coordinator.refresh()

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).toBeNull()
  })

  it('ignores an old response after changing projects', async () => {
    const {
      coordinator,
      submission,
      listActiveProjectExecutions,
      activate,
    } = setup()

    const pending =
      deferred<ExecutionHistoryResponse>()

    listActiveProjectExecutions
      .mockReturnValueOnce(pending.promise)
      .mockResolvedValueOnce([])

    activate()

    await vi.waitFor(() => {
      expect(listActiveProjectExecutions)
        .toHaveBeenCalledTimes(1)
    })

    activate(OTHER_PROJECT)

    await vi.waitFor(() => {
      expect(
        coordinator.getRunBlockReason(OTHER_PROJECT),
      ).toBeNull()
    })

    pending.resolve([
      entry(1),
    ])

    await pending.promise

    expect(
      submission.getSnapshot().phase,
    ).toBe('idle')

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).not.toBeNull()
  })

  it('aborts discovery when the workbench is unmounted', async () => {
    const {
      coordinator,
      submission,
      listActiveProjectExecutions,
      activate,
    } = setup()

    const pending =
      deferred<ExecutionHistoryResponse>()

    listActiveProjectExecutions.mockReturnValue(
      pending.promise,
    )

    const dispose = activate()

    await vi.waitFor(() => {
      expect(listActiveProjectExecutions)
        .toHaveBeenCalledTimes(1)
    })

        const signal = listActiveProjectExecutions.mock.calls[0][1]

    dispose()

    expect(signal?.aborted)
      .toBe(true)

    expect(
      coordinator.getSnapshot().phase,
    ).toBe('idle')

    pending.resolve([
      entry(1),
    ])

    await pending.promise

    expect(
      submission.getSnapshot().phase,
    ).toBe('idle')
  })

  it('refreshes discovery after settlement without replacing the verified result', async () => {
    const {
      coordinator,
      submission,
      listActiveProjectExecutions,
      activate,
    } = setup()

        listActiveProjectExecutions
      .mockResolvedValueOnce([entry(1)])
      .mockResolvedValueOnce([entry(2)])

    activate()

    await vi.waitFor(() => {
      expect(
        submission.getSnapshot().phase,
      ).toBe('recovered')
    })

    expect(
      submission.settle(
        entry(1, true).status,
      ),
    ).toBe(true)

    expect(
      coordinator.getRunBlockReason(PROJECT),
    ).not.toBeNull()

    await vi.waitFor(() => {
      expect(
        coordinator.getSnapshot(),
      ).toMatchObject({
        phase: 'ready',
        candidates: [
          {
            status: {
              executionId: 'execution-2',
            },
          },
        ],
      })
    })

    expect(
      submission.getSnapshot().phase,
    ).toBe('recovered-settled')

    expect(
      coordinator.select('execution-2'),
    ).toBe(true)
  })

  it('does not allow stale cleanup to cancel a newer activation', async () => {
    const {
      coordinator,
      listActiveProjectExecutions,
      activate,
    } = setup()

    listActiveProjectExecutions.mockResolvedValue([])

    const oldCleanup =
      activate()

    activate(OTHER_PROJECT)

    oldCleanup()

    await vi.waitFor(() => {
      expect(
        coordinator.getRunBlockReason(OTHER_PROJECT),
      ).toBeNull()
    })
  })
})
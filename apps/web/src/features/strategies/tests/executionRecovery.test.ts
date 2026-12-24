import {
  describe,
  expect,
  it,
} from 'vitest'

import type {
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import type {
  ExecutionHistoryEntry,
  ExecutionHistoryState,
} from '../types/executionHistory'

import {
  EXECUTION_RECOVERY_HISTORY_LIMIT,
  createExecutionRecoveryTarget,
  deriveExecutionRecoveryState,
  findExecutionRecoveryTarget,
  getSuggestedExecutionRecoveryTarget,
  hasOutstandingExecutionCandidates,
  describeExecutionRecovery,
} from '../types/executionRecovery'


const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

const RESULT_ID =
  '44444444-4444-4444-8444-444444444444'

const SUBMITTED_AT =
  '2026-12-22T10:00:00Z'

const STARTED_AT =
  '2026-12-22T10:00:01Z'

const CHANGED_AT =
  '2026-12-22T10:00:02Z'


function executionId(index: number): string {
  return (
    '00000000-0000-4000-8000-'
    + String(index).padStart(12, '0')
  )
}


function createEntry(
  index: number,
  state: ExecutionStatus['state'] = 'QUEUED',
): ExecutionHistoryEntry {
  const status: ExecutionStatus = {
    contractVersion: '1.0',
    executionId: executionId(index),
    state,
    submittedAt: SUBMITTED_AT,
    stateChangedAt: CHANGED_AT,
    stateRevision: 2,
    latestEventSequence: 3,

    ...(state === 'RUNNING' || state === 'SUCCEEDED'
      ? {
          startedAt: STARTED_AT,
        }
      : {}),

    ...(state === 'SUCCEEDED'
      || state === 'FAILED'
      || state === 'CANCELLED'
      || state === 'TIMED_OUT'
      ? {
          resultId: RESULT_ID,
          completedAt: CHANGED_AT,
        }
      : {}),

    ...(state === 'STOPPING' || state === 'CANCELLED'
      ? {
          stopReason: 'USER_CANCELLED' as const,
          stopRequestedAt: CHANGED_AT,
        }
      : {}),

    ...(state === 'TIMED_OUT'
      ? {
          stopReason: 'DEADLINE_EXCEEDED' as const,
          stopRequestedAt: CHANGED_AT,
        }
      : {}),

    ...(state === 'FAILED'
      ? {
          error: {
            code: 'INFRASTRUCTURE_FAILURE',
            message: 'Execution failed.',
            retryable: false,
          },
        }
      : {}),
  }

  return {
    status,
    revisionId: REVISION_ID,
    entryPointFileId: `file-${index}`,
    entryPointPath: `strategies/strategy-${index}.py`,
  }
}


function readyHistory(
  entries: readonly ExecutionHistoryEntry[],
  projectId = PROJECT_ID,
  limit = EXECUTION_RECOVERY_HISTORY_LIMIT,
): ExecutionHistoryState {
  return {
    phase: 'ready',
    projectId,
    limit,
    entries,
  }
}


describe('Execution recovery targets', () => {
  it.each([
    'QUEUED',
    'PREPARING',
    'RUNNING',
    'STOPPING',
    'FINALIZING',
    'RECONCILING',
  ] as const)(
    'recovers outstanding %s executions',
    state => {
      const entry = createEntry(1, state)

      const target = createExecutionRecoveryTarget(
        PROJECT_ID,
        entry,
      )

      expect(target).toEqual({
        projectId: PROJECT_ID,
        revisionId: REVISION_ID,
        entryPointFileId: entry.entryPointFileId,
        entryPointPath: entry.entryPointPath,
        status: entry.status,
      })
    },
  )

  it.each([
    'SUCCEEDED',
    'FAILED',
    'CANCELLED',
    'TIMED_OUT',
  ] as const)(
    'does not recover terminal %s executions',
    state => {
      expect(
        createExecutionRecoveryTarget(
          PROJECT_ID,
          createEntry(1, state),
        ),
      ).toBeNull()
    },
  )

  it('preserves the original source revision and entry point', () => {
    const entry = createEntry(7, 'RUNNING')

    const target = createExecutionRecoveryTarget(
      PROJECT_ID,
      entry,
    )

    expect(target?.revisionId).toBe(REVISION_ID)
    expect(target?.entryPointFileId).toBe('file-7')
    expect(target?.entryPointPath).toBe(
      'strategies/strategy-7.py',
    )
  })

  it('does not fabricate admission information', () => {
    const target = createExecutionRecoveryTarget(
      PROJECT_ID,
      createEntry(1),
    )

    expect(target).not.toBeNull()
    expect(target).not.toHaveProperty('receipt')
    expect(target).not.toHaveProperty('idempotencyKey')
    expect(target).not.toHaveProperty('archiveDigest')
    expect(target).not.toHaveProperty('intent')
    expect(target).not.toHaveProperty('attempt')
  })

  it('creates an independent status snapshot', () => {
    const entry = createEntry(1, 'RUNNING')

    const target = createExecutionRecoveryTarget(
      PROJECT_ID,
      entry,
    )

    expect(target?.status).toEqual(entry.status)
    expect(target?.status).not.toBe(entry.status)
  })
})


describe('Execution recovery discovery', () => {
  it('uses the maximum public history limit', () => {
    expect(EXECUTION_RECOVERY_HISTORY_LIMIT).toBe(200)
  })

  it('is idle without a server project', () => {
    expect(
      deriveExecutionRecoveryState(
        null,
        { phase: 'idle' },
      ),
    ).toEqual({
      phase: 'idle',
    })
  })

  it('requires history before resolving recovery', () => {
    expect(
      deriveExecutionRecoveryState(
        PROJECT_ID,
        { phase: 'idle' },
      ),
    ).toEqual({
      phase: 'checking',
      projectId: PROJECT_ID,
    })
  })

  it('rejects history belonging to another project', () => {
    expect(
      deriveExecutionRecoveryState(
        PROJECT_ID,
        readyHistory(
          [createEntry(1)],
          OTHER_PROJECT_ID,
        ),
      ),
    ).toEqual({
      phase: 'checking',
      projectId: PROJECT_ID,
    })
  })

  it('requires the maximum history window', () => {
    expect(
      deriveExecutionRecoveryState(
        PROJECT_ID,
        readyHistory(
          [createEntry(1)],
          PROJECT_ID,
          50,
        ),
      ),
    ).toEqual({
      phase: 'checking',
      projectId: PROJECT_ID,
    })
  })

  it('does not recover stale entries during loading', () => {
    const history: ExecutionHistoryState = {
      phase: 'loading',
      projectId: PROJECT_ID,
      limit: EXECUTION_RECOVERY_HISTORY_LIMIT,
      entries: [
        createEntry(1, 'RUNNING'),
      ],
    }

    expect(
      deriveExecutionRecoveryState(
        PROJECT_ID,
        history,
      ),
    ).toEqual({
      phase: 'checking',
      projectId: PROJECT_ID,
    })
  })

  it.each([
    'timeout',
    'transport',
  ] as const)(
    'preserves the %s discovery failure',
    reason => {
      const history: ExecutionHistoryState = {
        phase: 'error',
        projectId: PROJECT_ID,
        limit: EXECUTION_RECOVERY_HISTORY_LIMIT,
        entries: [
          createEntry(1, 'RUNNING'),
        ],
        reason,
      }

      expect(
        deriveExecutionRecoveryState(
          PROJECT_ID,
          history,
        ),
      ).toEqual({
        phase: 'unavailable',
        projectId: PROJECT_ID,
        reason,
      })
    },
  )

  it('accepts empty authoritative history', () => {
    expect(
      deriveExecutionRecoveryState(
        PROJECT_ID,
        readyHistory([]),
      ),
    ).toEqual({
      phase: 'ready',
      projectId: PROJECT_ID,
      coverage: 'not-truncated',
      candidates: [],
      suggestedExecutionId: null,
    })
  })

  it('excludes terminal executions from recovery', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1, 'SUCCEEDED'),
        createEntry(2, 'RUNNING'),
        createEntry(3, 'CANCELLED'),
        createEntry(4, 'TIMED_OUT'),
      ]),
    )

    expect(recovery).toMatchObject({
      phase: 'ready',
      coverage: 'not-truncated',
      candidates: [
        {
          status: {
            executionId: executionId(2),
            state: 'RUNNING',
          },
        },
      ],
      suggestedExecutionId: executionId(2),
    })
  })

  it('does not select terminal-only history', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1, 'SUCCEEDED'),
        createEntry(2, 'FAILED'),
      ]),
    )

    expect(recovery).toMatchObject({
      phase: 'ready',
      candidates: [],
      suggestedExecutionId: null,
    })

    expect(
      hasOutstandingExecutionCandidates(recovery),
    ).toBe(false)
  })

  it('preserves multiple outstanding executions', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(3, 'QUEUED'),
        createEntry(2, 'RUNNING'),
        createEntry(1, 'STOPPING'),
      ]),
    )

    expect(recovery).toMatchObject({
      phase: 'ready',
      candidates: [
        {
          status: {
            executionId: executionId(3),
          },
        },
        {
          status: {
            executionId: executionId(2),
          },
        },
        {
          status: {
            executionId: executionId(1),
          },
        },
      ],
      suggestedExecutionId: null,
    })

    expect(
      hasOutstandingExecutionCandidates(recovery),
    ).toBe(true)
  })

  it('marks a full history window as possibly truncated', () => {
    const entries = Array.from(
      {
        length: EXECUTION_RECOVERY_HISTORY_LIMIT,
      },
      (_, index) => createEntry(
        index + 1,
        'SUCCEEDED',
      ),
    )

    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory(entries),
    )

    expect(recovery).toMatchObject({
      phase: 'ready',
      coverage: 'possibly-truncated',
      candidates: [],
      suggestedExecutionId: null,
    })
  })

  it('does not automatically suggest a candidate from truncated history', () => {
    const entries = Array.from(
      {
        length: EXECUTION_RECOVERY_HISTORY_LIMIT,
      },
      (_, index) => createEntry(
        index + 1,
        index === 0 ? 'RUNNING' : 'SUCCEEDED',
      ),
    )

    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory(entries),
    )

    expect(recovery).toMatchObject({
      phase: 'ready',
      coverage: 'possibly-truncated',
      suggestedExecutionId: null,
    })

    expect(
      getSuggestedExecutionRecoveryTarget(
        recovery,
        PROJECT_ID,
      ),
    ).toBeNull()

    expect(
      findExecutionRecoveryTarget(
        recovery,
        PROJECT_ID,
        executionId(1),
      ),
    ).not.toBeNull()
  })

  it('recognizes a history window below the maximum', () => {
    const entries = Array.from(
      {
        length: EXECUTION_RECOVERY_HISTORY_LIMIT - 1,
      },
      (_, index) => createEntry(
        index + 1,
        'SUCCEEDED',
      ),
    )

    expect(
      deriveExecutionRecoveryState(
        PROJECT_ID,
        readyHistory(entries),
      ),
    ).toMatchObject({
      phase: 'ready',
      coverage: 'not-truncated',
    })
  })
})


describe('Execution recovery selection', () => {
  it('suggests the sole outstanding execution', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1, 'RUNNING'),
      ]),
    )

    const target =
      getSuggestedExecutionRecoveryTarget(
        recovery,
        PROJECT_ID,
      )

    expect(
      target?.status.executionId,
    ).toBe(executionId(1))
  })

  it('does not automatically select among multiple executions', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1, 'QUEUED'),
        createEntry(2, 'RUNNING'),
      ]),
    )

    expect(
      getSuggestedExecutionRecoveryTarget(
        recovery,
        PROJECT_ID,
      ),
    ).toBeNull()
  })

  it('resolves an explicitly selected execution', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1, 'QUEUED'),
        createEntry(2, 'RUNNING'),
      ]),
    )

    expect(
      findExecutionRecoveryTarget(
        recovery,
        PROJECT_ID,
        executionId(2),
      ),
    ).toMatchObject({
      status: {
        executionId: executionId(2),
        state: 'RUNNING',
      },
    })
  })

  it('rejects an execution from another project scope', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1),
      ]),
    )

    expect(
      findExecutionRecoveryTarget(
        recovery,
        OTHER_PROJECT_ID,
        executionId(1),
      ),
    ).toBeNull()

    expect(
      getSuggestedExecutionRecoveryTarget(
        recovery,
        OTHER_PROJECT_ID,
      ),
    ).toBeNull()
  })

  it('rejects an unknown execution identity', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1),
      ]),
    )

    expect(
      findExecutionRecoveryTarget(
        recovery,
        PROJECT_ID,
        executionId(99),
      ),
    ).toBeNull()
  })

  it('rejects an absent execution selection', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1),
      ]),
    )

    expect(
      findExecutionRecoveryTarget(
        recovery,
        PROJECT_ID,
        null,
      ),
    ).toBeNull()
  })

  it('does not resolve candidates while checking', () => {
    expect(
      findExecutionRecoveryTarget(
        {
          phase: 'checking',
          projectId: PROJECT_ID,
        },
        PROJECT_ID,
        executionId(1),
      ),
    ).toBeNull()
  })
})


describe('Execution recovery notices', () => {
  it('remains silent for idle recovery', () => {
    expect(
      describeExecutionRecovery({
        phase: 'idle',
      }),
    ).toBeNull()
  })

  it('describes server discovery', () => {
    expect(
      describeExecutionRecovery({
        phase: 'checking',
        projectId: PROJECT_ID,
      }),
    ).toContain('Checking the server')
  })

  it('reports discovery timeout', () => {
    expect(
      describeExecutionRecovery({
        phase: 'unavailable',
        projectId: PROJECT_ID,
        reason: 'timeout',
      }),
    ).toContain('timed out')
  })

  it('reports transport failure', () => {
    expect(
      describeExecutionRecovery({
        phase: 'unavailable',
        projectId: PROJECT_ID,
        reason: 'transport',
      }),
    ).toContain('unavailable')
  })

  it('remains silent for empty non-truncated history', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([]),
    )

    expect(
      describeExecutionRecovery(recovery),
    ).toBeNull()
  })

  it('reports one recoverable execution', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1),
      ]),
    )

    expect(
      describeExecutionRecovery(recovery),
    ).toContain('available for recovery')
  })

  it('requests selection for multiple outstanding executions', () => {
    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory([
        createEntry(1),
        createEntry(2, 'RUNNING'),
      ]),
    )

    expect(
      describeExecutionRecovery(recovery),
    ).toContain('Select an execution')
  })

  it('does not claim complete recovery from truncated history', () => {
    const entries = Array.from(
      {
        length: EXECUTION_RECOVERY_HISTORY_LIMIT,
      },
      (_, index) => createEntry(
        index + 1,
        'SUCCEEDED',
      ),
    )

    const recovery = deriveExecutionRecoveryState(
      PROJECT_ID,
      readyHistory(entries),
    )

    expect(
      describeExecutionRecovery(recovery),
    ).toContain(
      'Older executions may exist',
    )
  })
})
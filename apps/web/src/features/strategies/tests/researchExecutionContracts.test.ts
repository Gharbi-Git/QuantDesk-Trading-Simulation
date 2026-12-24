
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  QEC_VERSION,
  EXECUTION_STATES,
  TERMINAL_EXECUTION_STATES,
  isExecutionState,
  isTerminalExecutionState,
  isExecutionIdentifier,
  createScriptExecutionSubmission,
} from '../api/researchExecutionContracts'

import type {
  ExecutionReceipt,
  ExecutionStatus,
  ExecutionHistoryResponse,
  ExecutionErrorResponse,
} from '../api/researchExecutionContracts'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const EXECUTION_ID =
  '33333333-3333-4333-8333-333333333333'

const RESULT_ID =
  '44444444-4444-4444-8444-444444444444'

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

const FILE_ID = 'main-file'

const NOW = '2026-12-14T12:00:00Z'

// ============================================================
// QEC version and execution lifecycle
// ============================================================

describe('Research execution contracts', () => {
  it('uses QEC version 1.0', () => {
    expect(QEC_VERSION).toBe('1.0')
  })

  it('recognizes all ten public execution states', () => {
    expect(EXECUTION_STATES).toHaveLength(10)

    for (const state of EXECUTION_STATES) {
      expect(isExecutionState(state)).toBe(true)
    }
  })

  it('rejects unknown or malformed execution states', () => {
    for (const state of [
      'IDLE',
      'PENDING',
      'COMPLETED',
      'running',
      '',
      null,
      undefined,
      0,
      {},
    ]) {
      expect(isExecutionState(state)).toBe(false)
    }
  })

  it('recognizes exactly four terminal states', () => {
    expect(TERMINAL_EXECUTION_STATES).toEqual([
      'SUCCEEDED',
      'FAILED',
      'CANCELLED',
      'TIMED_OUT',
    ])

    for (const state of TERMINAL_EXECUTION_STATES) {
      expect(
        isTerminalExecutionState(state),
      ).toBe(true)
    }
  })

  it('does not treat intermediate states as terminal', () => {
    for (const state of [
      'QUEUED',
      'PREPARING',
      'RUNNING',
      'STOPPING',
      'FINALIZING',
      'RECONCILING',
    ]) {
      expect(
        isTerminalExecutionState(state),
      ).toBe(false)
    }
  })

  it('does not treat unknown values as terminal', () => {
    expect(
      isTerminalExecutionState('COMPLETED'),
    ).toBe(false)

    expect(
      isTerminalExecutionState(null),
    ).toBe(false)
  })
})

// ============================================================
// Execution identifiers
// ============================================================

describe('Research execution identifiers', () => {
  it('accepts valid QEC identifiers', () => {
    for (const value of [
      'main',
      'main-file',
      'file_001',
      'file.v1',
      'namespace:file',
      EXECUTION_ID,
      'a'.repeat(128),
    ]) {
      expect(
        isExecutionIdentifier(value),
      ).toBe(true)
    }
  })

  it('rejects malformed QEC identifiers', () => {
    for (const value of [
      '',
      ' ',
      'main file',
      'folder/main.py',
      'folder\\main.py',
      'main\n',
      'main\r',
      'main\t',
      'écriture',
      'a'.repeat(129),
      null,
      undefined,
      123,
    ]) {
      expect(
        isExecutionIdentifier(value),
      ).toBe(false)
    }
  })
})

// ============================================================
// Restricted SCRIPT submission
// ============================================================

describe('SCRIPT execution submission', () => {
  it('constructs the accepted QEC request', () => {
    const submission =
      createScriptExecutionSubmission(
        PROJECT_ID,
        REVISION_ID,
        FILE_ID,
      )

    expect(submission).toEqual({
      contractVersion: '1.0',
      projectId: PROJECT_ID,
      expectedRevision: REVISION_ID,
      entryPointFileId: FILE_ID,
      mode: 'SCRIPT',
      parameters: {},
      datasets: [],
    })
  })

  it('preserves the supplied committed revision', () => {
    const submission =
      createScriptExecutionSubmission(
        PROJECT_ID,
        REVISION_ID,
        FILE_ID,
      )

    expect(
      submission.expectedRevision,
    ).toBe(REVISION_ID)
  })

  it('leaves default profile resolution to the backend', () => {
    const submission =
      createScriptExecutionSubmission(
        PROJECT_ID,
        REVISION_ID,
        FILE_ID,
      )

    expect(submission).not.toHaveProperty(
      'environmentProfileId',
    )

    expect(submission).not.toHaveProperty(
      'resourceProfileId',
    )
  })

  it('rejects invalid project identifiers', () => {
    for (const projectId of [
      '',
      'invalid-project',
      EMPTY_GUID,
      `${PROJECT_ID}\n`,
    ]) {
      expect(() =>
        createScriptExecutionSubmission(
          projectId,
          REVISION_ID,
          FILE_ID,
        ),
      ).toThrow('valid project and committed revision')
    }
  })

  it('rejects invalid revision identifiers', () => {
    for (const revisionId of [
      '',
      'invalid-revision',
      EMPTY_GUID,
      `${REVISION_ID}\n`,
    ]) {
      expect(() =>
        createScriptExecutionSubmission(
          PROJECT_ID,
          revisionId,
          FILE_ID,
        ),
      ).toThrow('valid project and committed revision')
    }
  })

  it('rejects invalid entry-point identifiers', () => {
    for (const fileId of [
      '',
      ' ',
      'main file',
      'folder/main.py',
      'a'.repeat(129),
    ]) {
      expect(() =>
        createScriptExecutionSubmission(
          PROJECT_ID,
          REVISION_ID,
          fileId,
        ),
      ).toThrow('valid Python entry-point')
    }
  })

  it('creates independent submission objects', () => {
    const first =
      createScriptExecutionSubmission(
        PROJECT_ID,
        REVISION_ID,
        FILE_ID,
      )

    const second =
      createScriptExecutionSubmission(
        PROJECT_ID,
        REVISION_ID,
        FILE_ID,
      )

    expect(first).toEqual(second)

    expect(first).not.toBe(second)

    expect(first.parameters).not.toBe(
      second.parameters,
    )

    expect(first.datasets).not.toBe(
      second.datasets,
    )
  })
})

// ============================================================
// Public response contract examples
// ============================================================

describe('Execution response contracts', () => {
  it('represents admission receipts independently of status', () => {
    const receipt: ExecutionReceipt = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      state: 'QUEUED',
      submittedAt: NOW,
    }

    expect(receipt.state).toBe('QUEUED')

    expect(receipt).not.toHaveProperty(
      'stateRevision',
    )
  })

  it('represents a queued execution without a result', () => {
    const status: ExecutionStatus = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      state: 'QUEUED',
      submittedAt: NOW,
      stateChangedAt: NOW,
      stateRevision: 1,
      latestEventSequence: 1,
    }

    expect(
      isTerminalExecutionState(status.state),
    ).toBe(false)

    expect(status.resultId).toBeUndefined()

    expect(status.startedAt).toBeUndefined()
  })

  it('represents a cancellation request without settlement', () => {
    const status: ExecutionStatus = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      state: 'STOPPING',
      submittedAt: NOW,
      startedAt: NOW,
      stateChangedAt: NOW,
      stateRevision: 3,
      latestEventSequence: 4,
      stopReason: 'USER_CANCELLED',
      stopRequestedAt: NOW,
    }

    expect(
      isTerminalExecutionState(status.state),
    ).toBe(false)

    expect(status.completedAt).toBeUndefined()
  })

  it('represents infrastructure failure without confirmed launch', () => {
    const status: ExecutionStatus = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      state: 'FAILED',
      submittedAt: NOW,
      stateChangedAt: NOW,
      completedAt: NOW,
      stateRevision: 5,
      latestEventSequence: 7,
      resultId: RESULT_ID,
      error: {
        code: 'INFRASTRUCTURE_FAILURE',
        message: 'Execution recovered after worker failure.',
        retryable: false,
      },
    }

    expect(
      isTerminalExecutionState(status.state),
    ).toBe(true)

    expect(status.startedAt).toBeUndefined()

    expect(status.error?.code).toBe(
      'INFRASTRUCTURE_FAILURE',
    )
  })

  it('represents project execution history as an array', () => {
    const history: ExecutionHistoryResponse = [
      {
        status: {
          contractVersion: '1.0',
          executionId: EXECUTION_ID,
          state: 'SUCCEEDED',
          submittedAt: NOW,
          startedAt: NOW,
          completedAt: NOW,
          stateChangedAt: NOW,
          stateRevision: 4,
          latestEventSequence: 7,
          resultId: RESULT_ID,
        },
        revisionId: REVISION_ID,
        entryPointFileId: FILE_ID,
        entryPointPath: 'main.py',
      },
    ]

    expect(Array.isArray(history)).toBe(true)

    expect(history[0].revisionId).toBe(
      REVISION_ID,
    )

    expect(history[0].status.resultId).toBe(
      RESULT_ID,
    )
  })

  it('preserves structured QEC error information', () => {
    const response: ExecutionErrorResponse = {
      contractVersion: '1.0',
      error: {
        code: 'REVISION_CONFLICT',
        message: 'Save the current workspace before submitting.',
        retryable: false,
      },
    }

    expect(response.error.code).toBe(
      'REVISION_CONFLICT',
    )

    expect(response.error.retryable).toBe(false)
  })
})

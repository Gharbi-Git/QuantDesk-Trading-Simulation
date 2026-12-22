
import {
  createExecutionIdempotencyKey,
  researchExecutionApi,
  ResearchExecutionApiError,
} from '../api/researchExecutionApi'

import {
  isTerminalExecutionState,
} from '../api/researchExecutionContracts'

import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import type {
  ExecutionReceipt,
  ExecutionStatus,
} from '../api/researchExecutionContracts'

import type {
  CommittedExecutionTarget,
} from './serverExecutionTarget'

// ============================================================
// 1. Submission state
// ============================================================

export interface ExecutionSubmissionIntent {
  readonly target: CommittedExecutionTarget
  readonly idempotencyKey: string
}

export type ExecutionSubmissionState =
  | {
      readonly phase: 'idle'
    }
  | {
      readonly phase: 'submitting'
      readonly intent: ExecutionSubmissionIntent
      readonly attempt: number
    }
  | {
      readonly phase: 'uncertain'
      readonly intent: ExecutionSubmissionIntent
      readonly attempt: number
      readonly message: string
    }
  | {
      readonly phase: 'rejected'
      readonly message: string
    }
  | {
      readonly phase: 'admitted'
      readonly intent: ExecutionSubmissionIntent
      readonly attempt: number
      readonly receipt: ExecutionReceipt
    }
  | {
      readonly phase: 'settled'
      readonly intent: ExecutionSubmissionIntent
      readonly attempt: number
      readonly receipt: ExecutionReceipt
      readonly status: ExecutionStatus
    }

export type ExecutionSubmissionApi = Pick<
  ResearchExecutionApiClient,
  'submitExecution'
>

export interface ExecutionSubmissionDependencies {
  api?: ExecutionSubmissionApi
  createKey?: () => string
}

export interface ExecutionSubmissionController {
  getSnapshot(): ExecutionSubmissionState

  subscribe(listener: () => void): () => void

  start(
    target: CommittedExecutionTarget,
  ): Promise<boolean>

  retry(): Promise<boolean>

  settle(status: ExecutionStatus): boolean
}

// ============================================================
// 2. Definitive admission rejection
// ============================================================

const DEFINITIVE_REJECTIONS:
  Readonly<Record<string, number>> = {
    INVALID_CLIENT_ARGUMENT: 0,
    INVALID_REQUEST: 400,
    CONTRACT_VERSION_UNSUPPORTED: 400,
    AUTHENTICATION_REQUIRED: 401,
    ACCESS_DENIED: 403,
    RESOURCE_NOT_FOUND: 404,
    REVISION_CONFLICT: 409,
    REQUEST_TOO_LARGE: 413,
    MODE_UNAVAILABLE: 422,
    CAPABILITY_UNAVAILABLE: 422,
    RESOURCE_PROFILE_UNAVAILABLE: 422,
    ENVIRONMENT_UNAVAILABLE: 422,
    SOURCE_INVALID: 422,
    ENTRY_POINT_INVALID: 422,
    QUOTA_EXCEEDED: 429,
    CAPACITY_UNAVAILABLE: 503,
  }

function isDefinitiveRejection(
  error: unknown,
): boolean {
  return (
    error instanceof ResearchExecutionApiError
    && DEFINITIVE_REJECTIONS[error.code]
      === error.status
  )
}

function describeError(
  error: unknown,
): string {
  return error instanceof ResearchExecutionApiError
    ? `${error.code}: ${error.message}`
    : 'The execution server response could not be confirmed.'
}

// ============================================================
// 3. Immutable submission intent
// ============================================================

function createIntent(
  target: CommittedExecutionTarget,
  idempotencyKey: string,
): ExecutionSubmissionIntent {
  const copy = structuredClone(target)

  if (copy.submission.parameters) {
    Object.freeze(copy.submission.parameters)
  }

  if (copy.submission.datasets) {
    Object.freeze(copy.submission.datasets)
  }

  Object.freeze(copy.submission)
  Object.freeze(copy)

  return Object.freeze({
    target: copy,
    idempotencyKey,
  })
}

// ============================================================
// 4. Public state interpretation
// ============================================================

export function isAdmissionUnresolved(
  state: ExecutionSubmissionState,
): boolean {
  return (
    state.phase === 'submitting'
    || state.phase === 'uncertain'
  )
}

export function executionSubmissionBlockReason(
  state: ExecutionSubmissionState,
): string | null {
  switch (state.phase) {
    case 'submitting':
      return 'An execution submission is already in progress.'

    case 'uncertain':
      return 'Resolve the uncertain admission using Retry original submission.'

    case 'admitted':
      return 'An admitted execution is awaiting confirmed terminal settlement.'

    default:
      return null
  }
}

export function describeExecutionSubmission(
  state: ExecutionSubmissionState,
): string {
  switch (state.phase) {
    case 'idle':
      return ''

    case 'submitting':
      return `Submitting ${state.intent.target.entryPointPath}`
        + ` from revision ${state.intent.target.revisionNumber}`
        + ` (attempt ${state.attempt})...`

    case 'uncertain':
      return 'Admission could not be confirmed. '
        + 'The original execution may already exist. '
        + 'Retry the original submission rather than creating a new run. '
        + state.message

    case 'rejected':
      return 'Execution not admitted: '
        + state.message

    case 'admitted':
      return `Execution admitted: ${state.receipt.executionId}. `
        + `File: ${state.intent.target.entryPointPath}. `
        + `Revision: ${state.intent.target.revisionNumber}. `
        + `Admission receipt: ${state.receipt.state}. `
        + 'Live execution status is reported separately.'

    case 'settled':
      return `Execution settled: ${state.receipt.executionId}. `
        + `File: ${state.intent.target.entryPointPath}. `
        + `Revision: ${state.intent.target.revisionNumber}. `
        + `Final state: ${state.status.state}.`
  }
}

// ============================================================
// 5. Submission controller
// ============================================================

export function createExecutionSubmissionController(
  dependencies: ExecutionSubmissionDependencies = {},
): ExecutionSubmissionController {
  const api =
    dependencies.api ?? researchExecutionApi

  const createKey =
    dependencies.createKey
    ?? createExecutionIdempotencyKey

  let state: ExecutionSubmissionState = {
    phase: 'idle',
  }

  const listeners = new Set<() => void>()

  const getSnapshot = () => state

  function subscribe(
    listener: () => void,
  ): () => void {
    listeners.add(listener)

    return () => {
      listeners.delete(listener)
    }
  }

  function publish(
    next: ExecutionSubmissionState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  async function attemptAdmission(
    intent: ExecutionSubmissionIntent,
    attempt: number,
    recoveringUncertainty: boolean,
  ): Promise<boolean> {
    publish({
      phase: 'submitting',
      intent,
      attempt,
    })

    let receipt: ExecutionReceipt

    try {
      receipt = await api.submitExecution(
        structuredClone(intent.target.submission),
        intent.idempotencyKey,
      )
    } catch (error) {
      const message = describeError(error)

      if (
        !recoveringUncertainty
        && isDefinitiveRejection(error)
      ) {
        publish({
          phase: 'rejected',
          message,
        })
      } else {
        publish({
          phase: 'uncertain',
          intent,
          attempt,
          message,
        })
      }

      return true
    }

    publish({
      phase: 'admitted',
      intent,
      attempt,
      receipt: Object.freeze({ ...receipt }),
    })

    return true
  }

  // ----------------------------------------------------------
  // Begin a new logical execution.
  // ----------------------------------------------------------

  async function start(
    target: CommittedExecutionTarget,
  ): Promise<boolean> {
    if (
      executionSubmissionBlockReason(state)
      !== null
    ) {
      return false
    }

    let intent: ExecutionSubmissionIntent

    try {
      intent = createIntent(
        target,
        createKey(),
      )
    } catch {
      publish({
        phase: 'rejected',
        message:
          'Unable to create a secure execution submission identity.',
      })

      return true
    }

    return attemptAdmission(
      intent,
      1,
      false,
    )
  }

  // ----------------------------------------------------------
  // Retry an uncertain admission.
  // Preserve the original request and key.
  // ----------------------------------------------------------

  async function retry(): Promise<boolean> {
    if (state.phase !== 'uncertain') {
      return false
    }

    return attemptAdmission(
      state.intent,
      state.attempt + 1,
      true,
    )
  }

  // ----------------------------------------------------------
  // Release after FE5 confirms terminal evidence.
  //
  // The observer must first match terminal status
  // against the final event pair.
  // ----------------------------------------------------------

  function settle(
    status: ExecutionStatus,
  ): boolean {
    if (
      state.phase !== 'admitted'
      || !isTerminalExecutionState(status.state)
      || state.receipt.executionId.toLowerCase()
        !== status.executionId.toLowerCase()
      || state.receipt.submittedAt !== status.submittedAt
      || !status.resultId
      || !status.completedAt
    ) {
      return false
    }

    publish({
      ...state,
      phase: 'settled',
      status: Object.freeze(structuredClone(status)),
    })

    return true
  }

  return {
    getSnapshot,
    subscribe,
    start,
    retry,
    settle,
  }
}

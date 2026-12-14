
import {
  createExecutionIdempotencyKey,
  researchExecutionApi,
  ResearchExecutionApiError,
} from '../api/researchExecutionApi'

import type {
  ResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import type {
  ExecutionReceipt,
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
}

// ============================================================
// 2. Definitive admission rejection
// ============================================================

// These status/code combinations identify explicit
// admission rejections in the existing API.
//
// Generic HTTP errors, network failures and malformed
// successful responses do not establish non-admission.
//
// After an uncertain attempt, even a subsequent
// rejection cannot necessarily disprove the first
// admission. Keep the original intent in that case.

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
  if (
    !(error instanceof ResearchExecutionApiError)
  ) {
    return false
  }

  return (
    DEFINITIVE_REJECTIONS[error.code]
    === error.status
  )
}

function describeError(
  error: unknown,
): string {
  if (
    error instanceof ResearchExecutionApiError
  ) {
    return `${error.code}: ${error.message}`
  }

  return 'The execution server response could not be confirmed.'
}

// ============================================================
// 3. Freeze the original execution intent
// ============================================================

function createIntent(
  target: CommittedExecutionTarget,
  idempotencyKey: string,
): ExecutionSubmissionIntent {
  const copy = structuredClone(target)

  if (copy.submission.parameters) {
    Object.freeze(
      copy.submission.parameters,
    )
  }

  if (copy.submission.datasets) {
    Object.freeze(
      copy.submission.datasets,
    )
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
      return 'An execution has already been admitted in this workbench.'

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
      return (
        `Submitting ${state.intent.target.entryPointPath}`
        + ` from revision ${state.intent.target.revisionNumber}`
        + ` (attempt ${state.attempt})...`
      )

    case 'uncertain':
      return (
        'Admission could not be confirmed. '
        + 'The original execution may already exist. '
        + 'Retry the original submission rather than creating a new run. '
        + state.message
      )

    case 'rejected':
      return (
        'Execution not admitted: '
        + state.message
      )

    case 'admitted':
      return (
        `Execution admitted: ${state.receipt.executionId}. `
        + `File: ${state.intent.target.entryPointPath}. `
        + `Revision: ${state.intent.target.revisionNumber}. `
        + `Admission receipt: ${state.receipt.state}. `
        + 'Live execution status is not yet observed.'
      )
  }
}

// ============================================================
// 5. Framework-independent submission controller
// ============================================================

export function createExecutionSubmissionController(
  dependencies: ExecutionSubmissionDependencies = {},
): ExecutionSubmissionController {
  const api =
    dependencies.api
    ?? researchExecutionApi

  const createKey =
    dependencies.createKey
    ?? createExecutionIdempotencyKey

  let state: ExecutionSubmissionState = {
    phase: 'idle',
  }

  const listeners =
    new Set<() => void>()

  function getSnapshot():
    ExecutionSubmissionState {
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
    next: ExecutionSubmissionState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  // ----------------------------------------------------------
  // Execute one admission attempt.
  //
  // Publish the submitting state synchronously before
  // starting network communication. This protects
  // against rapid clicks and overlapping commands.
  // ----------------------------------------------------------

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
        structuredClone(
          intent.target.submission,
        ),

        intent.idempotencyKey,
      )
    } catch (error) {
      const message =
        describeError(error)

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

      receipt: Object.freeze({
        ...receipt,
      }),
    })

    return true
  }

  // ----------------------------------------------------------
  // Begin a new logical Run action.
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
  //
  // Never resolve another file, revision or configuration.
  // Never generate another idempotency key.
  // ----------------------------------------------------------

  async function retry():
    Promise<boolean> {
    if (state.phase !== 'uncertain') {
      return false
    }

    const {
      intent,
      attempt,
    } = state

    return attemptAdmission(
      intent,
      attempt + 1,
      true,
    )
  }

  return {
    getSnapshot,
    subscribe,
    start,
    retry,
  }
}

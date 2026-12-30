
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
  ExecutionRecoveryTarget,
} from './executionRecovery'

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
      | {
      readonly phase: 'recovered'
      readonly recoveryTarget: ExecutionRecoveryTarget
    }
  | {
      readonly phase: 'recovered-settled'
      readonly recoveryTarget: ExecutionRecoveryTarget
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

  recover(
    target: ExecutionRecoveryTarget,
  ): boolean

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
    DATASET_UNAVAILABLE: 422,
    DATASET_LIMIT: 422,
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
    copy.submission.datasets.forEach(d=>Object.freeze(d))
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

export function getExecutionSubmissionIdentity(
  state: ExecutionSubmissionState,
): Pick<
  ExecutionReceipt,
  'executionId' | 'submittedAt'
> | null {
  switch (state.phase) {
    case 'admitted':
    case 'settled':
      return state.receipt

    case 'recovered':
    case 'recovered-settled':
      return state.recoveryTarget.status

    default:
      return null
  }
}


export function isExecutionAwaitingSettlement(
  state: ExecutionSubmissionState,
): boolean {
  return (
    state.phase === 'admitted'
    || state.phase === 'recovered'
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

    case 'recovered':
      return 'A recovered execution is awaiting confirmed terminal settlement.'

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

    case 'recovered':
      return `Execution recovered: ${state.recoveryTarget.status.executionId}. `
        + `File: ${state.recoveryTarget.entryPointPath}. `
        + `Revision: ${state.recoveryTarget.revisionId}. `
        + 'Observing the original server execution.'

    case 'recovered-settled':
      return `Recovered execution settled: ${state.status.executionId}. `
        + `File: ${state.recoveryTarget.entryPointPath}. `
        + `Final state: ${state.status.state}.`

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

  // ----------------------------------------------------------
  // Recover an existing authoritative execution.
  // No admission request or idempotency key is created.
  // ----------------------------------------------------------

  function recover(
    target: ExecutionRecoveryTarget,
  ): boolean {
    if (
      executionSubmissionBlockReason(state) !== null
      || isTerminalExecutionState(target.status.state)
    ) {
      return false
    }

    const previous =
      getExecutionSubmissionIdentity(state)

    // Do not reopen a confirmed execution from stale history.
    if (
      previous
      && previous.executionId.toLowerCase()
        === target.status.executionId.toLowerCase()
    ) {
      return false
    }

    const recoveryTarget =
      structuredClone(target)

    Object.freeze(recoveryTarget.status)
    Object.freeze(recoveryTarget)

    publish({
      phase: 'recovered',
      recoveryTarget,
    })

    return true
  }


  // ----------------------------------------------------------
  // Release the execution lock after the observer confirms
  // authoritative terminal status and final event evidence.
  // ----------------------------------------------------------

  function settle(
    status: ExecutionStatus,
  ): boolean {
    const current = state

    if (
      current.phase !== 'admitted'
      && current.phase !== 'recovered'
    ) {
      return false
    }

    const identity =
      current.phase === 'admitted'
        ? current.receipt
        : current.recoveryTarget.status

    if (
      !isTerminalExecutionState(status.state)
      || identity.executionId.toLowerCase()
        !== status.executionId.toLowerCase()
      || identity.submittedAt !== status.submittedAt
      || !status.resultId
      || !status.completedAt
    ) {
      return false
    }

    const confirmed =
      Object.freeze(structuredClone(status))

    if (current.phase === 'recovered') {
      const discovered =
        current.recoveryTarget.status

      if (
        status.stateRevision
          <= discovered.stateRevision

        || status.latestEventSequence
          < discovered.latestEventSequence
      ) {
        return false
      }

      publish({
        ...current,
        phase: 'recovered-settled',
        status: confirmed,
      })
    } else {
      publish({
        ...current,
        phase: 'settled',
        status: confirmed,
      })
    }

    return true
  }
  return {
    getSnapshot,
    subscribe,
    start,
    retry,
    recover,
    settle,
  }
}

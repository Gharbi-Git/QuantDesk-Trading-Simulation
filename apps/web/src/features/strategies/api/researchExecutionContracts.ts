
import type {
  ResearchGuid,
  ResearchUtcDateTime,
} from './researchContracts'

export const QEC_VERSION = '1.0' as const

// A successful active discovery includes every outstanding execution.
export const MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS = 200

export const EXECUTION_STATES = [
  'QUEUED',
  'PREPARING',
  'RUNNING',
  'STOPPING',
  'FINALIZING',
  'RECONCILING',
  'SUCCEEDED',
  'FAILED',
  'CANCELLED',
  'TIMED_OUT',
] as const

export const TERMINAL_EXECUTION_STATES = [
  'SUCCEEDED',
  'FAILED',
  'CANCELLED',
  'TIMED_OUT',
] as const

export type ExecutionState =
  typeof EXECUTION_STATES[number]

export type TerminalExecutionState =
  typeof TERMINAL_EXECUTION_STATES[number]

export type ExecutionStopReason =
  | 'USER_CANCELLED'
  | 'DEADLINE_EXCEEDED'
  | 'RESOURCE_LIMIT'
  | 'POLICY_REVOKED'
  | 'INFRASTRUCTURE_FAILURE'

export interface ExecutionError {
  code: string
  message: string
  retryable: boolean
  correlationId?: string
  field?: string
}

export interface ExecutionErrorResponse {
  contractVersion: typeof QEC_VERSION
  error: ExecutionError
}

// SCRIPT remains the only enabled mode. Exact market bindings require the opt-in mvp-004 policy.
export interface MarketRunDataset {
  datasetId: string
  version: string
  alias: string
  format: 'csv'
}

export interface ScriptExecutionSubmission {
  contractVersion: typeof QEC_VERSION
  projectId: ResearchGuid
  expectedRevision: ResearchGuid
  entryPointFileId: string
  mode: 'SCRIPT'
  environmentProfileId?: string
  resourceProfileId?: 'standard'
  workingDirectory?: string
  parameters?: Record<string, never>
  datasets?: MarketRunDataset[]
}

// The receipt acknowledges admission.
// It is not a live execution status.

export interface ExecutionReceipt {
  contractVersion: typeof QEC_VERSION
  executionId: ResearchGuid
  state: ExecutionState
  submittedAt: ResearchUtcDateTime
}

// Authoritative execution lifecycle information.

export interface ExecutionStatus
  extends ExecutionReceipt {

  stateRevision: number

  stateChangedAt: ResearchUtcDateTime

  latestEventSequence: number

  startedAt?: ResearchUtcDateTime

  completedAt?: ResearchUtcDateTime

  stopReason?: ExecutionStopReason

  stopRequestedAt?: ResearchUtcDateTime

  resultId?: ResearchGuid

  error?: ExecutionError
}

// Actual .NET history response.
// This endpoint returns an array, not a paginated envelope.

export interface ExecutionHistoryEntry {
  status: ExecutionStatus
  revisionId: ResearchGuid
  entryPointFileId: string
  entryPointPath: string
}

export type ExecutionHistoryResponse =
  ExecutionHistoryEntry[]

// ============================================================
// Execution state helpers
// ============================================================

export function isExecutionState(
  value: unknown,
): value is ExecutionState {
  return EXECUTION_STATES.some(
    state => state === value,
  )
}

export function isTerminalExecutionState(
  value: unknown,
): value is TerminalExecutionState {
  return TERMINAL_EXECUTION_STATES.some(
    state => state === value,
  )
}

// ============================================================
// Execution identifier validation
// ============================================================

function isNonEmptyGuid(
  value: string,
): boolean {
  return (
    typeof value === 'string'
    && value.length === 36
    && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
    && value !== '00000000-0000-0000-0000-000000000000'
  )
}

export function isExecutionIdentifier(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length >= 1
    && value.length <= 128
    && !/[^A-Za-z0-9_.:-]/.test(value)
  )
}

// ============================================================
// Restricted SCRIPT submission construction
// ============================================================

// The caller must provide the committed revision
// and its entry-point file identifier.
//
// Never derive these from an uncommitted editor buffer.

export function createScriptExecutionSubmission(
  projectId: ResearchGuid,
  revisionId: ResearchGuid,
  entryPointFileId: string,
): ScriptExecutionSubmission {
  if (
    !isNonEmptyGuid(projectId)
    || !isNonEmptyGuid(revisionId)
  ) {
    throw new Error(
      'A valid project and committed revision are required.',
    )
  }

  if (!isExecutionIdentifier(entryPointFileId)) {
    throw new Error(
      'A valid Python entry-point file identifier is required.',
    )
  }

  return {
    contractVersion: QEC_VERSION,

    projectId,

    expectedRevision: revisionId,

    entryPointFileId,

    mode: 'SCRIPT',

    parameters: {},

    datasets: [],
  }
}

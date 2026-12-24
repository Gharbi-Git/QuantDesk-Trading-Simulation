
import type {
  ResearchUtcDateTime,
  ResearchJsonObject,
} from './researchContracts'

import type {
  QEC_VERSION,
  ExecutionState,
  TerminalExecutionState,
  ExecutionStopReason,
  ExecutionError,
} from './researchExecutionContracts'

// ============================================================
// Public QEC execution evidence
// ============================================================

export type ExecutionMode =
  | 'SCRIPT'
  | 'RESEARCH'
  | 'MODEL'
  | 'BACKTEST'
  | 'SIMULATION'

export type ActiveExecutionState =
  Exclude<ExecutionState, TerminalExecutionState>

export type ExecutionContractVersion =
  typeof QEC_VERSION

// ============================================================
// Collection status and diagnostics
// ============================================================

export type ExecutionCollectionReason =
  | 'OUTPUT_LIMIT'
  | 'BUFFER_LIMIT'
  | 'EVENT_LIMIT'
  | 'ARTIFACT_LIMIT'
  | 'ARTIFACT_REJECTED'
  | 'STRUCTURED_LIMIT'
  | 'STRUCTURED_INVALID'
  | 'COLLECTION_FAILED'

export type ExecutionOutputStatus =
  | 'COMPLETE'
  | 'PARTIAL'
  | 'UNAVAILABLE'
  | 'NOT_APPLICABLE'

export type ExecutionResultCollectionStatus =
  | 'DISABLED'
  | 'NOT_APPLICABLE'
  | 'COMPLETE'
  | 'PARTIAL'
  | 'UNAVAILABLE'

export type ExecutionCollectionEvidence<
  TStatus extends string,
> =
  | {
      status: Extract<
        TStatus,
        'PARTIAL' | 'UNAVAILABLE'
      >
      reason: ExecutionCollectionReason
    }
  | {
      status: Exclude<
        TStatus,
        'PARTIAL' | 'UNAVAILABLE'
      >
      reason?: never
    }

export type ExecutionDiagnosticSeverity =
  | 'INFO'
  | 'WARNING'
  | 'ERROR'

export type ExecutionDiagnosticOrigin =
  | 'USER_CODE'
  | 'SUPERVISOR'
  | 'APPLICATION'

export interface ExecutionDiagnosticLocation {
  path: string
  line: number
  column?: number
}

export interface ExecutionDiagnostic {
  diagnosticId: string
  severity: ExecutionDiagnosticSeverity
  code: string
  message: string
  origin: ExecutionDiagnosticOrigin
  location?: ExecutionDiagnosticLocation
}

// ============================================================
// Execution events
// ============================================================

export const EXECUTION_EVENT_TYPES = [
  'STATE_CHANGED',
  'STDOUT',
  'STDERR',
  'PROGRESS',
  'DIAGNOSTIC',
  'OUTPUT_TRUNCATED',
  'RESULT_AVAILABLE',
  'EXECUTION_COMPLETED',
] as const

export type ExecutionEventType =
  typeof EXECUTION_EVENT_TYPES[number]

export type ExecutionStateChangedPayload =
  | {
      state: 'QUEUED' | 'PREPARING' | 'RUNNING'
      stateRevision: number
      stopReason?: never
    }
  | {
      state: 'STOPPING'
      stateRevision: number
      stopReason: ExecutionStopReason
    }
  | {
      state: 'FINALIZING' | 'RECONCILING'
      stateRevision: number
      stopReason?: ExecutionStopReason
    }

export interface ExecutionLogPayload {
  text: string
}

export interface ExecutionProgressPayload {
  fraction: number
  message?: string
}

export interface ExecutionDiagnosticPayload {
  diagnostic: ExecutionDiagnostic
}

export type ExecutionTruncationChannel =
  | 'STDOUT'
  | 'STDERR'
  | 'COMBINED'
  | 'STRUCTURED'
  | 'ARTIFACTS'

export interface ExecutionTruncationPayload {
  channel: ExecutionTruncationChannel
  reason: ExecutionCollectionReason
}

export interface ExecutionResultAvailablePayload {
  resultId: string
}

export interface ExecutionCompletedPayload {
  state: TerminalExecutionState
  stateRevision: number
  resultId: string
  completedAt: ResearchUtcDateTime
}

export interface ExecutionEventPayloadMap {
  STATE_CHANGED: ExecutionStateChangedPayload
  STDOUT: ExecutionLogPayload
  STDERR: ExecutionLogPayload
  PROGRESS: ExecutionProgressPayload
  DIAGNOSTIC: ExecutionDiagnosticPayload
  OUTPUT_TRUNCATED: ExecutionTruncationPayload
  RESULT_AVAILABLE: ExecutionResultAvailablePayload
  EXECUTION_COMPLETED: ExecutionCompletedPayload
}

// ============================================================
// Discriminated event union
// ============================================================

export interface ExecutionEventEnvelope {
  contractVersion: ExecutionContractVersion
  executionId: string
  eventSequence: number
  occurredAt: ResearchUtcDateTime
}

export type ExecutionEventOf<
  T extends ExecutionEventType,
> = ExecutionEventEnvelope & {
  type: T
  payload: ExecutionEventPayloadMap[T]
}

export type ExecutionEvent = {
  [T in ExecutionEventType]: ExecutionEventOf<T>
}[ExecutionEventType]

export type ExecutionLogEvent =
  | ExecutionEventOf<'STDOUT'>
  | ExecutionEventOf<'STDERR'>

export interface ExecutionEventPage {
  contractVersion: ExecutionContractVersion
  executionId: string
  events: ExecutionEvent[]
  earliestAvailableSequence: number
  latestSequence: number
  nextAfterSequence: number
  hasMore: boolean
}

// ============================================================
// Native process evidence
// ============================================================

type ExecutionProcessTermination =
  | {
      exitCode?: number
      terminationSignal?: never
    }
  | {
      exitCode?: never
      terminationSignal: string
    }

export type ExecutionLaunchedProcess = {
  launched: true
  startedAt?: ResearchUtcDateTime
  exitedAt?: ResearchUtcDateTime
  launchStatus?: never
} & ExecutionProcessTermination

export interface ExecutionNotLaunchedProcess {
  launched: false
  launchStatus?: never
  startedAt?: never
  exitedAt?: never
  exitCode?: never
  terminationSignal?: never
}

export interface ExecutionUnknownLaunchProcess {
  launched: null
  launchStatus: 'UNKNOWN'
  startedAt?: never
  exitedAt?: never
  exitCode?: never
  terminationSignal?: never
}

export type ExecutionProcessEvidence =
  | ExecutionLaunchedProcess
  | ExecutionNotLaunchedProcess
  | ExecutionUnknownLaunchProcess

// Frontend interpretation, not a QEC wire field.

export type ExecutionLaunchClassification =
  | 'LAUNCHED'
  | 'NOT_LAUNCHED'
  | 'UNKNOWN'

// ============================================================
// Output collection metadata
// ============================================================

export interface ExecutionStreamEvidence {
  capturedBytes: number
  discardedBytes?: number
}

export type ExecutionOutputEvidence =
  ExecutionCollectionEvidence<ExecutionOutputStatus>
  & {
    stdout: ExecutionStreamEvidence
    stderr: ExecutionStreamEvidence
  }

// ============================================================
// Structured quantitative results
// ============================================================

export interface ExecutionMetric {
  metricId: string
  name: string

  // Decimal strings must remain strings.
  // Never automatically convert them to Number.

  value: number | string

  unit: string
  currency?: string
  description?: string
  origin: 'USER_CODE'
}

export type ExecutionColumnLogicalType =
  | 'STRING'
  | 'BOOLEAN'
  | 'INTEGER'
  | 'NUMBER'
  | 'DECIMAL'
  | 'DATE'
  | 'DATETIME'

export interface ExecutionTableColumn {
  name: string
  logicalType: ExecutionColumnLogicalType
  unit?: string
  currency?: string
}

export interface ExecutionTable {
  tableId: string
  name: string
  artifactId: string
  rowCount?: number
  columns?: ExecutionTableColumn[]
}

export interface ExecutionChart {
  chartId: string
  name: string
  artifactId: string
  description?: string
}

export type ExecutionStructuredResults =
  ExecutionCollectionEvidence<
    ExecutionResultCollectionStatus
  > & {
    metrics: ExecutionMetric[]
    tables: ExecutionTable[]
    charts: ExecutionChart[]
  }

// ============================================================
// Artifact metadata
// ============================================================

export type ExecutionArtifactMediaType =
  | 'text/csv'
  | 'image/png'
  | 'application/json'
  | 'application/vnd.apache.parquet'
  | 'application/vnd.openxmlformats-officedocument.spreadsheetml.sheet'
  | 'application/pdf'
  | 'application/octet-stream'

export interface ExecutionArtifact {
  artifactId: string
  relativePath: string
  displayName: string
  mediaType: ExecutionArtifactMediaType
  sizeBytes: number
  contentDigest: string
  origin: 'USER_CODE'
  createdAt: ResearchUtcDateTime
}

export type ExecutionArtifactCollection =
  ExecutionCollectionEvidence<
    ExecutionResultCollectionStatus
  > & {
    entries: ExecutionArtifact[]
  }

export type ExecutionArtifactAvailability = {
  contractVersion: ExecutionContractVersion
  executionId: string
  artifactId: string
} & (
  | {
      status: 'AVAILABLE'
      reason?: never
    }
  | {
      status: 'EXPIRED'
      reason: 'CONTENT_EXPIRED'
    }
  | {
      status: 'REVOKED'
      reason: 'CONTENT_REVOKED'
    }
)

// ============================================================
// Native resource usage
// ============================================================

export interface ExecutionResourceUsage {
  wallTimeMs?: number
  cpuTimeMs?: number
  peakMemoryBytes?: number
  peakWritableBytes?: number
}

// ============================================================
// Public reproducibility evidence
// ============================================================

export interface ExecutionSourceEvidence {
  projectId: string
  revisionId: string
  snapshotId: string
  entryPointFileId: string
  archiveDigest: string
  entryPointPath: string
}

export interface ExecutionEnvironmentEvidence {
  profileId: string
  environmentId: string
  version: string
  digest: string
  pythonVersion: string
}

export interface ExecutionResourceLimits {
  cpuMillicores: number
  memoryBytes: number
  wallTimeMs: number
  maxProcesses: number
  writableBytes: number
  maxWritableFiles: number
  maxOutputBytes: number
  maxDatasetBytes: number
  maxDatasetCount: number
  maxArtifactBytes: number
  maxArtifactFileBytes: number
  maxArtifactCount: number
}

export interface ExecutionResourceEvidence {
  profileId: string
  policyVersion: string
  limits: ExecutionResourceLimits
}

export interface ExecutionDatasetEvidence {
  datasetId: string
  version: string
  alias: string
  format: 'csv' | 'parquet'
  contentDigest: string
  schemaRef: string
  provenanceRef: string
}

export interface ExecutionReproducibility {
  mode: ExecutionMode
  source: ExecutionSourceEvidence
  environment: ExecutionEnvironmentEvidence
  resources: ExecutionResourceEvidence
  parameters: ResearchJsonObject
  datasets: ExecutionDatasetEvidence[]
  workingDirectory?: string
  runnerVersion?: string
  sdkVersion?: string
}

// ============================================================
// Terminal execution results
// ============================================================

export interface ExecutionResultBase {
  contractVersion: ExecutionContractVersion
  executionId: string
  resultId: string

  submittedAt: ResearchUtcDateTime
  completedAt: ResearchUtcDateTime

  output: ExecutionOutputEvidence
  diagnostics: ExecutionDiagnostic[]

  structuredResults: ExecutionStructuredResults
  artifacts: ExecutionArtifactCollection

  resourceUsage: ExecutionResourceUsage
  reproducibility: ExecutionReproducibility
  workspacePublication?: {
    status: 'PUBLISHED' | 'UNCHANGED' | 'CONFLICT' | 'REJECTED' | 'UNAVAILABLE' | 'NOT_APPLICABLE'
    workingDirectory: string
    revisionId?: string
    candidateExpiresAt?: ResearchUtcDateTime
    captureDigest?: string
  }
}

export type SuccessfulExecutionResult =
  ExecutionResultBase & {
    state: 'SUCCEEDED'

    process: {
      launched: true
      startedAt: ResearchUtcDateTime
      exitedAt: ResearchUtcDateTime
      exitCode: 0
      terminationSignal?: never
      launchStatus?: never
    }

    stopReason?: never
    error?: never
  }

export type FailedExecutionResult =
  ExecutionResultBase & {
    state: 'FAILED'
    process: ExecutionProcessEvidence
    stopReason?:
      | 'RESOURCE_LIMIT'
      | 'POLICY_REVOKED'
      | 'INFRASTRUCTURE_FAILURE'
    error: ExecutionError
  }

export type CancelledExecutionResult =
  ExecutionResultBase & {
    state: 'CANCELLED'
    process: ExecutionProcessEvidence
    stopReason: 'USER_CANCELLED'
    error?: ExecutionError
  }

export type TimedOutExecutionResult =
  ExecutionResultBase & {
    state: 'TIMED_OUT'
    process: ExecutionProcessEvidence
    stopReason: 'DEADLINE_EXCEEDED'
    error?: ExecutionError
  }

export type ExecutionResult =
  | SuccessfulExecutionResult
  | FailedExecutionResult
  | CancelledExecutionResult
  | TimedOutExecutionResult

// ============================================================
// Pure frontend evidence helpers
// ============================================================

export function isExecutionEventType(
  value: unknown,
): value is ExecutionEventType {
  return EXECUTION_EVENT_TYPES.some(
    type => type === value,
  )
}

export function isExecutionLogEvent(
  event: ExecutionEvent,
): event is ExecutionLogEvent {
  return (
    event.type === 'STDOUT'
    || event.type === 'STDERR'
  )
}

export function classifyExecutionLaunch(
  process: ExecutionProcessEvidence,
): ExecutionLaunchClassification {
  if (process.launched === null) {
    return 'UNKNOWN'
  }

  return process.launched
    ? 'LAUNCHED'
    : 'NOT_LAUNCHED'
}

export function isExecutionOutputAvailable(
  output: ExecutionOutputEvidence,
): boolean {
  return (
    output.status === 'COMPLETE'
    || output.status === 'PARTIAL'
  )
}

export function isExecutionOutputComplete(
  output: ExecutionOutputEvidence,
): boolean {
  return output.status === 'COMPLETE'
}

export function isValidExecutionEventCursor(
  value: unknown,
): value is number {
  return (
    typeof value === 'number'
    && Number.isSafeInteger(value)
    && value >= 0
  )
}

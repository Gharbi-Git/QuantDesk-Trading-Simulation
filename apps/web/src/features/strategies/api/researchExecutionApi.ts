
import {
  ResearchApiError,
} from './researchApi'

import {
  QEC_VERSION,
  MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS,
  isExecutionIdentifier,
  isExecutionState,
  isTerminalExecutionState,
  createScriptExecutionSubmission,
} from './researchExecutionContracts'

import {
  isValidExecutionEventCursor,
} from './researchExecutionEvidence'

import {
  QecWireError,
  QEC_MAX_RESPONSE_BYTES,
  QEC_MAX_RESULT_BYTES,
  QEC_MAX_ERROR_BYTES,
  readQecResponse,
} from './researchExecutionWire'

import {
  decodeExecutionEventPage,
  decodeExecutionResult,
  ExecutionEvidenceValidationError,
} from './researchExecutionValidation'

import type {
  ResearchGuid,
} from './researchContracts'

import type {
  ScriptExecutionSubmission,
  ExecutionReceipt,
  ExecutionStatus,
  ExecutionHistoryResponse,
  ExecutionError,
} from './researchExecutionContracts'

import type {
  ExecutionEventPage,
  ExecutionResult,
} from './researchExecutionEvidence'

// ============================================================
// 1. Transport configuration
// ============================================================

const RESEARCH_PATH = '/api/research'

const CSRF_PATH = '/api/auth/csrf'

const CSRF_HEADER = 'X-CSRF-TOKEN'

const IDEMPOTENCY_HEADER = 'Idempotency-Key'

const DEFAULT_PAGE_LIMIT = 100

const MAX_PAGE_LIMIT = 200

const STOP_REASONS = [
  'USER_CANCELLED',
  'DEADLINE_EXCEEDED',
  'RESOURCE_LIMIT',
  'POLICY_REVOKED',
  'INFRASTRUCTURE_FAILURE',
] as const

type FetchImplementation = typeof fetch

type JsonRecord = Record<string, unknown>

interface ExecutionRequestOptions {
  method: 'GET' | 'POST'
  expectedStatuses: readonly number[]
  body?: string
  idempotencyKey?: string
  signal?: AbortSignal
  maxResponseBytes?: number
}

interface ReceivedJson {
  status: number
  payload: unknown
}

export interface ExecutionHistoryQuery {
  limit?: number
}

export interface ExecutionEventsQuery {
  afterSequence?: number
  limit?: number
}

// ============================================================
// 2. Structured execution errors
// ============================================================

export class ResearchExecutionApiError
  extends ResearchApiError {

  readonly retryable: boolean

  readonly correlationId?: string

  readonly field?: string

  constructor(
    status: number,
    code: string,
    message: string,
    retryable = false,
    correlationId?: string,
    field?: string,
    cause?: unknown,
  ) {
    super(status, code, message, cause)

    this.name = 'ResearchExecutionApiError'

    this.retryable = retryable

    this.correlationId = correlationId

    this.field = field
  }

  get isResultNotReady(): boolean {
    return (
      this.status === 409
      && this.code === 'RESULT_NOT_READY'
    )
  }

  get isRevisionConflict(): boolean {
    return (
      this.status === 409
      && this.code === 'REVISION_CONFLICT'
    )
  }

  get isIdempotencyConflict(): boolean {
    return (
      this.status === 409
      && this.code === 'IDEMPOTENCY_CONFLICT'
    )
  }

  get isCapacityUnavailable(): boolean {
    return this.code === 'CAPACITY_UNAVAILABLE'
  }

  get isQuotaExceeded(): boolean {
    return this.status === 429
  }
}

// ============================================================
// 3. Validation primitives
// ============================================================

function isRecord(
  value: unknown,
): value is JsonRecord {
  return (
    typeof value === 'object'
    && value !== null
    && !Array.isArray(value)
  )
}

function isAbortError(
  error: unknown,
): boolean {
  return (
    isRecord(error)
    && error.name === 'AbortError'
  )
}

function isNonEmptyString(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.trim().length > 0
  )
}

function isGuid(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length === 36
    && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value)
    && value !== '00000000-0000-0000-0000-000000000000'
  )
}

function sameGuid(
  left: string,
  right: string,
): boolean {
  return left.toLowerCase() === right.toLowerCase()
}

function isUtcTimestamp(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length <= 40
    && value.endsWith('Z')
    && /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d+)?Z$/.test(value)
    && Number.isFinite(Date.parse(value))
  )
}

function isPositiveSafeInteger(
  value: unknown,
): value is number {
  return (
    typeof value === 'number'
    && Number.isSafeInteger(value)
    && value > 0
  )
}

function isStopReason(
  value: unknown,
): boolean {
  return STOP_REASONS.some(
    reason => reason === value,
  )
}

function isExecutionError(
  value: unknown,
): value is ExecutionError {
  return (
    isRecord(value)
    && isNonEmptyString(value.code)
    && isNonEmptyString(value.message)
    && typeof value.retryable === 'boolean'
    && (
      value.correlationId === undefined
      || isExecutionIdentifier(value.correlationId)
    )
    && (
      value.field === undefined
      || isNonEmptyString(value.field)
    )
  )
}

function invalidArgument(
  message: string,
): ResearchExecutionApiError {
  return new ResearchExecutionApiError(
    0,
    'INVALID_CLIENT_ARGUMENT',
    message,
  )
}

function invalidResponse(
  status: number,
  message: string,
): ResearchExecutionApiError {
  return new ResearchExecutionApiError(
    status,
    'INVALID_RESPONSE_BODY',
    message,
  )
}

function requireGuid(
  value: unknown,
  field: string,
): string {
  if (!isGuid(value)) {
    throw invalidArgument(
      `${field} must be a valid non-empty GUID.`,
    )
  }

  return value
}

function requirePageLimit(
  value: number | undefined,
): number {
  const limit = value ?? DEFAULT_PAGE_LIMIT

  if (
    !Number.isSafeInteger(limit)
    || limit < 1
    || limit > MAX_PAGE_LIMIT
  ) {
    throw invalidArgument(
      'Page limit must be an integer between 1 and 200.',
    )
  }

  return limit
}

function projectExecutionsPath(
  projectId: ResearchGuid,
): string {
  return (
    `${RESEARCH_PATH}/projects/`
    + `${requireGuid(projectId, 'projectId')}/executions`
  )
}

function executionPath(
  executionId: ResearchGuid,
): string {
  return (
    `${RESEARCH_PATH}/executions/`
    + requireGuid(executionId, 'executionId')
  )
}

// ============================================================
// 4. Public response validation
// ============================================================

function isReceipt(
  value: unknown,
): value is ExecutionReceipt {
  return (
    isRecord(value)
    && value.contractVersion === QEC_VERSION
    && isGuid(value.executionId)
    && isExecutionState(value.state)
    && isUtcTimestamp(value.submittedAt)
  )
}

function isStatus(
  value: unknown,
): value is ExecutionStatus {
  if (!isRecord(value) || !isReceipt(value)) {
    return false
  }

  const status = value as JsonRecord & ExecutionReceipt

  if (
    !isPositiveSafeInteger(status.stateRevision)
    || !isPositiveSafeInteger(status.latestEventSequence)
    || !isUtcTimestamp(status.stateChangedAt)
  ) {
    return false
  }

  if (
    status.startedAt !== undefined
    && !isUtcTimestamp(status.startedAt)
  ) {
    return false
  }

  if (
    status.error !== undefined
    && !isExecutionError(status.error)
  ) {
    return false
  }

  if (
    status.stopReason !== undefined
    && !isStopReason(status.stopReason)
  ) {
    return false
  }

  if (
    status.stopRequestedAt !== undefined
    && !isUtcTimestamp(status.stopRequestedAt)
  ) {
    return false
  }

  if (
    (status.stopReason === undefined)
    !== (status.stopRequestedAt === undefined)
  ) {
    return false
  }

  if (isTerminalExecutionState(status.state)) {
    if (
      !isUtcTimestamp(status.completedAt)
      || !isGuid(status.resultId)
    ) {
      return false
    }
  } else if (
    status.completedAt !== undefined
    || status.resultId !== undefined
  ) {
    return false
  }

  switch (status.state) {
    case 'RUNNING':
      return isUtcTimestamp(status.startedAt)

    case 'STOPPING':
      return isStopReason(status.stopReason)

    case 'SUCCEEDED':
      return (
        isUtcTimestamp(status.startedAt)
        && status.error === undefined
        && status.stopReason === undefined
      )

    case 'FAILED':
      return (
        isExecutionError(status.error)
        && (
          status.stopReason === undefined
          || status.stopReason === 'RESOURCE_LIMIT'
          || status.stopReason === 'POLICY_REVOKED'
          || status.stopReason === 'INFRASTRUCTURE_FAILURE'
        )
      )

    case 'CANCELLED':
      return status.stopReason === 'USER_CANCELLED'

    case 'TIMED_OUT':
      return status.stopReason === 'DEADLINE_EXCEEDED'

    default:
      return true
  }
}

function readReceipt(
  response: ReceivedJson,
): ExecutionReceipt {
  if (
    !isReceipt(response.payload)
    || response.payload.state !== 'QUEUED'
  ) {
    throw invalidResponse(
      response.status,
      'The server returned an invalid admission receipt.',
    )
  }

  return response.payload
}

function readStatus(
  response: ReceivedJson,
  executionId: ResearchGuid,
): ExecutionStatus {
  if (
    !isStatus(response.payload)
    || !sameGuid(
      response.payload.executionId,
      executionId,
    )
  ) {
    throw invalidResponse(
      response.status,
      'The server returned invalid execution status.',
    )
  }

  return response.payload
}

function readHistory(
  response: ReceivedJson,
  limit: number,
): ExecutionHistoryResponse {
  const payload = response.payload

  if (
    !Array.isArray(payload)
    || payload.length > limit
  ) {
    throw invalidResponse(
      response.status,
      'The server returned invalid execution history.',
    )
  }

  const seen = new Set<string>()

  for (const entry of payload) {
    if (
      !isRecord(entry)
      || !isStatus(entry.status)
      || !isGuid(entry.revisionId)
      || !isExecutionIdentifier(entry.entryPointFileId)
      || !isNonEmptyString(entry.entryPointPath)
    ) {
      throw invalidResponse(
        response.status,
        'The server returned an invalid history entry.',
      )
    }

    const id = entry.status.executionId.toLowerCase()

    if (seen.has(id)) {
      throw invalidResponse(
        response.status,
        'Execution history contains duplicate identities.',
      )
    }

    seen.add(id)
  }

  return payload as ExecutionHistoryResponse
}

// Raw evidence methods validate the common envelope.
//
// Complete structural and semantic validation is
// applied by the typed evidence methods below.
//
// Keep raw methods available for transport regression.
// UI consumers must use the validated typed methods.

function readEvidenceEnvelope(
  response: ReceivedJson,
  executionId: ResearchGuid,
): unknown {
  const payload = response.payload

  if (
    !isRecord(payload)
    || payload.contractVersion !== QEC_VERSION
    || !isGuid(payload.executionId)
    || !sameGuid(payload.executionId, executionId)
  ) {
    throw invalidResponse(
      response.status,
      'The server returned invalid execution evidence.',
    )
  }

  return payload
}

// ============================================================
// 5. HTTP response parsing
// ============================================================

function isJsonResponse(
  response: Response,
): boolean {
  const contentType =
    response.headers.get('content-type')

  if (!contentType) {
    return false
  }

  const mediaType = contentType
    .split(';')[0]
    .trim()
    .toLowerCase()

  return (
    mediaType === 'application/json'
    || mediaType.endsWith('+json')
  )
}

function fallbackHttpCode(
  status: number,
): string {
  switch (status) {
    case 400:
      return 'BAD_REQUEST'

    case 401:
      return 'AUTHENTICATION_REQUIRED'

    case 403:
      return 'ACCESS_DENIED'

    case 404:
      return 'RESOURCE_NOT_FOUND'

    case 409:
      return 'CONFLICT'

    case 413:
      return 'REQUEST_TOO_LARGE'

    case 422:
      return 'UNPROCESSABLE_ENTITY'

    case 429:
      return 'QUOTA_EXCEEDED'

    case 503:
      return 'SERVICE_UNAVAILABLE'

    default:
      return `HTTP_${status}`
  }
}

async function readHttpError(
  response: Response,
  signal?: AbortSignal,
): Promise<ResearchExecutionApiError> {
  let payload: unknown

  if (isJsonResponse(response)) {
    try {
      payload = await readQecResponse(
        response,
        QEC_MAX_ERROR_BYTES,
        signal,
      )

      signal?.throwIfAborted()
    } catch (error) {
      if (
        signal?.aborted
        || isAbortError(error)
      ) {
        throw error
      }
    }
  }

  // Public QEC error envelope.

  if (
    isRecord(payload)
    && payload.contractVersion === QEC_VERSION
    && isExecutionError(payload.error)
  ) {
    const error = payload.error

    return new ResearchExecutionApiError(
      response.status,
      error.code,
      error.message,
      error.retryable,
      error.correlationId,
      error.field,
    )
  }

  // Existing BFF middleware may use the older
  // flat Research API error envelope.

  if (
    isRecord(payload)
    && isNonEmptyString(payload.code)
    && isNonEmptyString(payload.error)
  ) {
    return new ResearchExecutionApiError(
      response.status,
      payload.code,
      payload.error,
    )
  }

  // Never trust malformed or ambiguous error envelopes.

  return new ResearchExecutionApiError(
    response.status,
    fallbackHttpCode(response.status),
    `Execution API request failed: HTTP ${response.status}.`,
  )
}

async function readJson(
  response: Response,
  signal?: AbortSignal,
  maxBytes = QEC_MAX_RESPONSE_BYTES,
): Promise<unknown> {
  signal?.throwIfAborted()

  if (!isJsonResponse(response)) {
    throw new ResearchExecutionApiError(
      response.status,
      'INVALID_RESPONSE_CONTENT_TYPE',
      'The server did not return JSON.',
    )
  }

  try {
    const payload = await readQecResponse(
      response,
      maxBytes,
      signal,
    )

    signal?.throwIfAborted()

    return payload
  } catch (error) {
    if (
      signal?.aborted
      || isAbortError(error)
    ) {
      throw error
    }

    if (
      error instanceof QecWireError
      && error.code !== 'INVALID_JSON'
    ) {
      throw new ResearchExecutionApiError(
        response.status,
        'INVALID_QEC_WIRE',
        'The server response violates the QEC wire policy.',
        false,
        undefined,
        undefined,
        error,
      )
    }

    throw new ResearchExecutionApiError(
      response.status,
      'INVALID_JSON_RESPONSE',
      'The server returned malformed JSON.',
      false,
      undefined,
      undefined,
      error,
    )
  }
}

// ============================================================
// 6. Submission identity and validation
// ============================================================

// Generate one key per logical Run action.
//
// If the network response is lost, the caller must
// retain the same key AND the same submission.

export function createExecutionIdempotencyKey(): string {
  return globalThis.crypto.randomUUID()
}

function serializeSubmission(
  submission: ScriptExecutionSubmission,
): string {
  if (
    !isRecord(submission)
    || submission.contractVersion !== QEC_VERSION
    || submission.mode !== 'SCRIPT'
  ) {
    throw invalidArgument(
      'Only QEC 1.0 SCRIPT submission is supported.',
    )
  }

  const allowedFields = new Set([
    'contractVersion',
    'projectId',
    'expectedRevision',
    'entryPointFileId',
    'mode',
    'environmentProfileId',
    'resourceProfileId',
    'workingDirectory',
    'parameters',
    'datasets',
  ])

  if (
    Object.keys(submission).some(
      key => !allowedFields.has(key),
    )
  ) {
    throw invalidArgument(
      'Unsupported execution submission field.',
    )
  }

  requireGuid(
    submission.projectId,
    'projectId',
  )

  requireGuid(
    submission.expectedRevision,
    'expectedRevision',
  )

  if (
    !isExecutionIdentifier(
      submission.entryPointFileId,
    )
  ) {
    throw invalidArgument(
      'Invalid entry-point file identifier.',
    )
  }

  if (
    submission.parameters !== undefined
    && (
      !isRecord(submission.parameters)
      || Object.keys(submission.parameters).length !== 0
    )
  ) {
    throw invalidArgument(
      'Parameter binding is not supported.',
    )
  }

  if (
    submission.datasets !== undefined
    && (
      !Array.isArray(submission.datasets)
      || submission.datasets.length > 4
      || submission.datasets.some(d => !isRecord(d) || Object.keys(d).length !== 4 ||
        typeof d.datasetId !== 'string' || !/^md-(xetr|xeur)-[a-z0-9]{12}$/.test(d.datasetId) ||
        typeof d.version !== 'string' || !/^[a-f0-9]{64}$/.test(d.version) ||
        typeof d.alias !== 'string' || !/^[a-z][a-z0-9_]{0,63}$/.test(d.alias) || d.format !== 'csv')
      || new Set(submission.datasets.map(d=>d.alias)).size !== submission.datasets.length
    )
  ) {
    throw invalidArgument(
      'Invalid market dataset binding.',
    )
  }

  if (
    submission.environmentProfileId !== undefined
    && !isExecutionIdentifier(
      submission.environmentProfileId,
    )
  ) {
    throw invalidArgument(
      'Invalid environment profile identifier.',
    )
  }

  if (
    submission.resourceProfileId !== undefined
    && submission.resourceProfileId !== 'standard'
  ) {
    throw invalidArgument(
      'Only the standard resource profile is supported.',
    )
  }

  // Build a new canonical request rather than
  // serializing arbitrary frontend state.

  const body = createScriptExecutionSubmission(
    submission.projectId,
    submission.expectedRevision,
    submission.entryPointFileId,
  )

  if (submission.environmentProfileId !== undefined) {
    body.environmentProfileId =
      submission.environmentProfileId
  }

  if (submission.resourceProfileId !== undefined) {
    body.resourceProfileId =
      submission.resourceProfileId
  }

  if (submission.workingDirectory !== undefined) {
    const cwd = submission.workingDirectory
    if (typeof cwd !== 'string' || new TextEncoder().encode(cwd).length > 512 ||
        (cwd !== '' && cwd.split('/').some(part => !part || part === '.' || part === '..' || /[\u0000-\u001f\u007f\\:]/u.test(part)))) {
      throw invalidArgument('Working directory must be a relative project folder.')
    }
    body.workingDirectory = cwd
  }
  if(submission.datasets?.length) body.datasets=submission.datasets.map(d=>({datasetId:d.datasetId,version:d.version,alias:d.alias,format:d.format}))
  return JSON.stringify(body)
}

// ============================================================
// 7. Validated evidence error mapping
// ============================================================

function decodeValidatedEvidence<T>(
  decode: () => T,
): T {
  try {
    return decode()
  } catch (error) {
    if (
      error instanceof
        ExecutionEvidenceValidationError
    ) {
      throw new ResearchExecutionApiError(
        200,
        'INVALID_EXECUTION_EVIDENCE',
        'The server returned inconsistent execution evidence.',
        false,
        undefined,
        undefined,
        error,
      )
    }

    throw error
  }
}

// ============================================================
// 8. Authenticated API client factory
// ============================================================

export function createResearchExecutionApiClient(
  fetchImplementation: FetchImplementation =
    (input, init) => globalThis.fetch(input, init),
) {
  // ----------------------------------------------------------
  // Authenticated HTTP transport
  // ----------------------------------------------------------

  async function send(
    path: string,
    init: RequestInit,
  ): Promise<Response> {
    init.signal?.throwIfAborted()

    try {
      const response = await fetchImplementation(path, {
        ...init,
        credentials: 'same-origin',
        cache: 'no-store',
        redirect: 'error',
      })

      init.signal?.throwIfAborted()

      return response
    } catch (error) {
      if (
        init.signal?.aborted
        || isAbortError(error)
      ) {
        throw error
      }

      throw new ResearchExecutionApiError(
        0,
        'NETWORK_ERROR',
        'Unable to communicate with the execution server.',
        false,
        undefined,
        undefined,
        error,
      )
    }
  }

  // ----------------------------------------------------------
  // CSRF token acquisition
  // ----------------------------------------------------------

  async function getCsrfToken(
    signal?: AbortSignal,
  ): Promise<string> {
    const response = await send(CSRF_PATH, {
      method: 'GET',

      headers: {
        Accept: 'application/json',
      },

      signal,
    })

    if (!response.ok) {
      throw await readHttpError(
        response,
        signal,
      )
    }

    if (response.status !== 200) {
      throw new ResearchExecutionApiError(
        response.status,
        'UNEXPECTED_HTTP_STATUS',
        'Unexpected CSRF response status.',
      )
    }

    const payload = await readJson(
      response,
      signal,
    )

    if (
      !isRecord(payload)
      || !isNonEmptyString(payload.csrfToken)
      || /[,\r\n]/.test(payload.csrfToken)
    ) {
      throw new ResearchExecutionApiError(
        response.status,
        'INVALID_CSRF_TOKEN',
        'The server returned an invalid CSRF token.',
      )
    }

    return payload.csrfToken
  }

  // ----------------------------------------------------------
  // Authenticated QEC request
  // ----------------------------------------------------------

  async function request(
    path: string,
    options: ExecutionRequestOptions,
  ): Promise<ReceivedJson> {
    options.signal?.throwIfAborted()

    const headers = new Headers({
      Accept: 'application/json',
    })

    if (options.body !== undefined) {
      headers.set(
        'Content-Type',
        'application/json',
      )
    }

    if (options.idempotencyKey !== undefined) {
      headers.set(
        IDEMPOTENCY_HEADER,
        options.idempotencyKey,
      )
    }

    if (options.method === 'POST') {
      const token = await getCsrfToken(
        options.signal,
      )

      headers.set(
        CSRF_HEADER,
        token,
      )
    }

    const response = await send(path, {
      method: options.method,
      headers,
      body: options.body,
      signal: options.signal,
    })

    if (!response.ok) {
      throw await readHttpError(
        response,
        options.signal,
      )
    }

    if (
      !options.expectedStatuses.includes(
        response.status,
      )
    ) {
      throw new ResearchExecutionApiError(
        response.status,
        'UNEXPECTED_HTTP_STATUS',
        `Unexpected execution response: HTTP ${response.status}.`,
      )
    }

    return {
      status: response.status,

      payload: await readJson(
        response,
        options.signal,
        options.maxResponseBytes
          ?? QEC_MAX_RESPONSE_BYTES,
      ),
    }
  }

  // ==========================================================
  // 9. Public execution transport methods
  // ==========================================================

  const transport = {
    // --------------------------------------------------------
    // Submit execution
    // --------------------------------------------------------

    async submitExecution(
      submission: ScriptExecutionSubmission,
      idempotencyKey: string,
      signal?: AbortSignal,
    ): Promise<ExecutionReceipt> {
      if (!isExecutionIdentifier(idempotencyKey)) {
        throw invalidArgument(
          'A valid execution idempotency key is required.',
        )
      }

      const body = serializeSubmission(submission)

      const response = await request(
        projectExecutionsPath(submission.projectId),
        {
          method: 'POST',

          expectedStatuses: [200, 202],

          body,

          idempotencyKey,

          signal,
        },
      )

      return readReceipt(response)
    },

    // --------------------------------------------------------
    // Retrieve authoritative execution status
    // --------------------------------------------------------

    async getExecutionStatus(
      executionId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ExecutionStatus> {
      const response = await request(
        executionPath(executionId),
        {
          method: 'GET',

          expectedStatuses: [200],

          signal,
        },
      )

      return readStatus(
        response,
        executionId,
      )
    },

    // --------------------------------------------------------
    // Project execution history
    // --------------------------------------------------------

    async listProjectExecutions(
      projectId: ResearchGuid,
      query: ExecutionHistoryQuery = {},
      signal?: AbortSignal,
    ): Promise<ExecutionHistoryResponse> {
      const limit = requirePageLimit(
        query.limit,
      )

      const response = await request(
        `${projectExecutionsPath(projectId)}?limit=${limit}`,
        {
          method: 'GET',

          expectedStatuses: [200],

          signal,
        },
      )

      return readHistory(
        response,
        limit,
      )
    },
        // --------------------------------------------------------
    // Authoritative active execution discovery (not history)
    // --------------------------------------------------------
    async listActiveProjectExecutions(
      projectId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ExecutionHistoryResponse> {
      const response = await request(
        `${projectExecutionsPath(projectId)}/active`,
        {
          method: 'GET',
          expectedStatuses: [200],
          signal,
        },
      )

      const entries = readHistory(
        response,
        MAX_ACTIVE_EXECUTION_DISCOVERY_RESULTS,
      )

      if (entries.some(entry =>
        isTerminalExecutionState(entry.status.state),
      )) {
        throw invalidResponse(
          response.status,
          'Active execution discovery contains terminal executions.',
        )
      }

      return entries
    },

    // --------------------------------------------------------
    // Request execution cancellation
    // --------------------------------------------------------

    async cancelExecution(
      executionId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ExecutionStatus> {
      const response = await request(
        `${executionPath(executionId)}/cancel`,
        {
          method: 'POST',

          expectedStatuses: [200],

          signal,
        },
      )

      return readStatus(
        response,
        executionId,
      )
    },

    // --------------------------------------------------------
    // Retrieve raw terminal execution evidence
    // --------------------------------------------------------

    async getExecutionResultRaw(
      executionId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<unknown> {
      const response = await request(
        `${executionPath(executionId)}/result`,
        {
          method: 'GET',

          expectedStatuses: [200],

          maxResponseBytes: QEC_MAX_RESULT_BYTES,

          signal,
        },
      )

      return readEvidenceEnvelope(
        response,
        executionId,
      )
    },

    // --------------------------------------------------------
    // Retrieve raw ordered execution events
    // --------------------------------------------------------

    async getExecutionEventsRaw(
      executionId: ResearchGuid,
      query: ExecutionEventsQuery = {},
      signal?: AbortSignal,
    ): Promise<unknown> {
      const afterSequence =
        query.afterSequence ?? 0

      if (
        !isValidExecutionEventCursor(afterSequence)
      ) {
        throw invalidArgument(
          'Invalid execution event cursor.',
        )
      }

      const limit = requirePageLimit(
        query.limit,
      )

      const parameters = new URLSearchParams({
        afterSequence: String(afterSequence),

        limit: String(limit),
      })

      const response = await request(
        `${executionPath(executionId)}/events?${parameters}`,
        {
          method: 'GET',

          expectedStatuses: [200],

          signal,
        },
      )

      return readEvidenceEnvelope(
        response,
        executionId,
      )
    },
  }

  // ==========================================================
  // 10. Validated public execution API
  // ==========================================================

  return {
    ...transport,

    // --------------------------------------------------------
    // Retrieve validated terminal execution result
    // --------------------------------------------------------

    async getExecutionResult(
      executionId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ExecutionResult> {
      const payload =
        await transport.getExecutionResultRaw(
          executionId,
          signal,
        )

      return decodeValidatedEvidence(() =>
        decodeExecutionResult(
          payload,
          executionId.toLowerCase(),
        ),
      )
    },

    // --------------------------------------------------------
    // Retrieve validated ordered execution events
    // --------------------------------------------------------

    async getExecutionEvents(
      executionId: ResearchGuid,
      query: ExecutionEventsQuery = {},
      signal?: AbortSignal,
    ): Promise<ExecutionEventPage> {
      const afterSequence =
        query.afterSequence ?? 0

      const limit = requirePageLimit(
        query.limit,
      )

      const payload =
        await transport.getExecutionEventsRaw(
          executionId,
          {
            afterSequence,
            limit,
          },
          signal,
        )

      return decodeValidatedEvidence(() =>
        decodeExecutionEventPage(
          payload,
          executionId.toLowerCase(),
          afterSequence,
          limit,
        ),
      )
    },
  }
}

// ============================================================
// 11. Production API client
// ============================================================

export type ResearchExecutionApiClient =
  ReturnType<typeof createResearchExecutionApiClient>

export const researchExecutionApi =
  createResearchExecutionApiClient()

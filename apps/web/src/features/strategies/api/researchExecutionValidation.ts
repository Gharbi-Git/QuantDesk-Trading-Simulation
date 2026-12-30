
import {
  event as validateEventSchema,
  page as validatePageSchema,
  result as validateResultSchema,
} from 'virtual:quantdesk-qec-validators'

import type {
  ExecutionDiagnostic,
  ExecutionEvent,
  ExecutionEventPage,
  ExecutionResourceLimits,
  ExecutionResult,
} from './researchExecutionEvidence'

// ============================================================
// 1. Validation limits
// ============================================================

const KIB = 1024

const MIB = KIB * KIB

const MAX_EVENT_BYTES = MIB

const MAX_PAGE_BYTES = 2 * MIB

const MAX_RESULT_BYTES = MIB

const MAX_LOG_BYTES = 16 * KIB

const MAX_PARAMETER_BYTES = 64 * KIB

const MAX_DESCRIPTOR_BYTES = 128 * KIB

const MAX_MESSAGE_BYTES = 1024

const MAX_FIELD_BYTES = 256

const MAX_JSON_DEPTH = 64

const MAX_JSON_NODES = 250_000

const encoder = new TextEncoder()

// ============================================================
// 2. Structured validation errors
// ============================================================

export class ExecutionEvidenceValidationError
  extends Error {

  readonly code: string

  constructor(code: string) {
    super(
      `Invalid execution evidence: ${code}.`,
    )

    this.name =
      'ExecutionEvidenceValidationError'

    this.code = code
  }
}

function requireEvidence(
  condition: unknown,
  code: string,
): asserts condition {
  if (!condition) {
    throw new ExecutionEvidenceValidationError(
      code,
    )
  }
}

// ============================================================
// 3. JSON integrity and byte limits
// ============================================================

function byteLength(
  value: string,
): number {
  return encoder.encode(value).byteLength
}

function hasUnpairedSurrogate(
  value: string,
): boolean {
  for (
    let index = 0;
    index < value.length;
    index++
  ) {
    const unit = value.charCodeAt(index)

    if (unit >= 0xd800 && unit <= 0xdbff) {
      const next = value.charCodeAt(index + 1)

      if (
        !Number.isFinite(next)
        || next < 0xdc00
        || next > 0xdfff
      ) {
        return true
      }

      index++
    } else if (
      unit >= 0xdc00
      && unit <= 0xdfff
    ) {
      return true
    }
  }

  return false
}

function validateString(
  value: string,
): void {
  requireEvidence(
    !hasUnpairedSurrogate(value),
    'INVALID_UNICODE',
  )
}

function jsonByteLength(
  value: unknown,
): number {
  const text = JSON.stringify(value)

  requireEvidence(
    typeof text === 'string',
    'INVALID_JSON_VALUE',
  )

  return byteLength(text)
}

// Validate already-decoded JSON values before passing
// them to the compiled recursive schema validators.
//
// Original numeric token precision is a separate
// responsibility introduced in FE2B.2.

function validateJsonTree(
  value: unknown,
  maxBytes: number,
): void {
  const stack: Array<{
    value: unknown
    depth: number
  }> = [
    {
      value,
      depth: 0,
    },
  ]

  const seen = new Set<object>()

  let count = 0

  while (stack.length > 0) {
    const current = stack.pop()!

    const node = current.value

    count++

    requireEvidence(
      count <= MAX_JSON_NODES,
      'JSON_NODE_LIMIT',
    )

    requireEvidence(
      current.depth <= MAX_JSON_DEPTH,
      'JSON_DEPTH_LIMIT',
    )

    if (
      node === null
      || typeof node === 'boolean'
    ) {
      continue
    }

    if (typeof node === 'string') {
      validateString(node)

      requireEvidence(
        byteLength(node) <= maxBytes,
        'JSON_BYTE_LIMIT',
      )

      continue
    }

    if (typeof node === 'number') {
      requireEvidence(
        Number.isFinite(node)
        && Math.abs(node)
          <= Number.MAX_SAFE_INTEGER,
        'UNSAFE_JSON_NUMBER',
      )

      continue
    }

    requireEvidence(
      typeof node === 'object',
      'INVALID_JSON_VALUE',
    )

    requireEvidence(
      !seen.has(node),
      'NON_JSON_OBJECT_GRAPH',
    )

    seen.add(node)

    if (Array.isArray(node)) {
      for (const item of node) {
        stack.push({
          value: item,
          depth: current.depth + 1,
        })
      }

      continue
    }

    const prototype = Object.getPrototypeOf(node)

    requireEvidence(
      prototype === Object.prototype
      || prototype === null,
      'INVALID_JSON_OBJECT',
    )

    for (
      const [key, child]
      of Object.entries(node)
    ) {
      validateString(key)

      stack.push({
        value: child,
        depth: current.depth + 1,
      })
    }
  }

  requireEvidence(
    jsonByteLength(value) <= maxBytes,
    'JSON_BYTE_LIMIT',
  )
}

// ============================================================
// 4. Semantic validation primitives
// ============================================================

function requireUnique<T>(
  values: readonly T[],
  getIdentity: (value: T) => string,
  code: string,
): void {
  const seen = new Set<string>()

  for (const value of values) {
    const identity = getIdentity(value)

    requireEvidence(
      !seen.has(identity),
      code,
    )

    seen.add(identity)
  }
}

// Schema validation has already established
// RFC3339 UTC timestamp syntax.
//
// Preserve fractional timestamp ordering beyond
// JavaScript Date's millisecond precision.

function timestampKey(
  timestamp: string,
): string {
  const [whole, fraction = ''] =
    timestamp.slice(0, -1).split('.')

  requireEvidence(
    !whole.startsWith('0000-')
    && Number.isFinite(
      Date.parse(`${whole}Z`),
    ),
    'INVALID_TIMESTAMP',
  )

  return (
    `${whole}.${fraction.padEnd(20, '0')}`
  )
}

function timestampLessOrEqual(
  left: string,
  right: string,
): boolean {
  return (
    timestampKey(left)
    <= timestampKey(right)
  )
}

function requireTimestampOrder(
  ...timestamps: Array<string | undefined>
): void {
  let previous: string | undefined

  for (const timestamp of timestamps) {
    if (timestamp === undefined) {
      continue
    }

    const current = timestampKey(timestamp)

    if (previous !== undefined) {
      requireEvidence(
        previous <= current,
        'TIMESTAMP_ORDER',
      )
    }

    previous = current
  }
}

// Use exact integer arithmetic for summed counters.

function requireWithinBudget(
  values: readonly number[],
  budget: number,
  code: string,
): void {
  let total = 0n

  const limit = BigInt(budget)

  for (const value of values) {
    total += BigInt(value)

    requireEvidence(
      total <= limit,
      code,
    )
  }
}

// ============================================================
// 5. Portable path validation
// ============================================================

function validatePortablePath(
  path: string,
): string {
  requireEvidence(
    path.normalize('NFC') === path,
    'PATH_NORMALIZATION',
  )

  const segments = path.split('/')

  requireEvidence(
    byteLength(path) <= 512
    && segments.length <= 16,
    'PATH_BOUNDS',
  )

  const reservedDevice =
    /^(?:CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[1-9¹²³]|LPT[1-9¹²³])$/i

  for (const segment of segments) {
    requireEvidence(
      segment.length > 0
      && byteLength(segment) <= 128,
      'PATH_BOUNDS',
    )

    requireEvidence(
      segment !== '.'
      && segment !== '..'
      && !segment.endsWith('.')
      && !segment.endsWith(' '),
      'PATH_UNSAFE',
    )

    requireEvidence(
      !/[<>:"\\|?*\u0000-\u001f\u007f]/.test(
        segment,
      ),
      'PATH_UNSAFE',
    )

    const baseName = segment
      .split('.')[0]
      .replace(/ +$/, '')

    requireEvidence(
      !reservedDevice.test(baseName),
      'PATH_UNSAFE',
    )
  }

  // Browser-side case-insensitive comparison.
  // The backend retains authority over full
  // Unicode case-folding and filesystem policy.

  return path.toLowerCase()
}

// ============================================================
// 6. Diagnostic and error evidence
// ============================================================

function validateDiagnostic(
  diagnostic: ExecutionDiagnostic,
): void {
  requireEvidence(
    byteLength(diagnostic.message)
      <= MAX_MESSAGE_BYTES,
    'DIAGNOSTIC_MESSAGE_BYTES',
  )

  if (diagnostic.location !== undefined) {
    validatePortablePath(
      diagnostic.location.path,
    )
  }
}

// ============================================================
// 7. Event validation
// ============================================================

function validateEventSemantics(
  event: ExecutionEvent,
): void {
  requireEvidence(
    jsonByteLength(event) <= MAX_EVENT_BYTES,
    'EVENT_BYTES',
  )

  timestampKey(event.occurredAt)

  switch (event.type) {
    case 'STDOUT':
    case 'STDERR':
      requireEvidence(
        byteLength(event.payload.text)
          <= MAX_LOG_BYTES,
        'LOG_CHUNK_BYTES',
      )

      break

    case 'DIAGNOSTIC':
      validateDiagnostic(
        event.payload.diagnostic,
      )

      break

    case 'EXECUTION_COMPLETED':
      timestampKey(
        event.payload.completedAt,
      )

      break
  }
}

export function decodeExecutionEvent(
  value: unknown,
): ExecutionEvent {
  validateJsonTree(
    value,
    MAX_EVENT_BYTES,
  )

  requireEvidence(
    validateEventSchema(value),
    'EVENT_SCHEMA',
  )

  // This assertion follows successful validation
  // against the authoritative repository schema.

  const event = value as ExecutionEvent

  validateEventSemantics(event)

  return event
}

// ============================================================
// 8. Ordered event-page validation
// ============================================================

export function decodeExecutionEventPage(
  value: unknown,
  expectedExecutionId: string,
  afterSequence = 0,
  limit = 200,
): ExecutionEventPage {
  requireEvidence(
    Number.isSafeInteger(afterSequence)
    && afterSequence >= 0,
    'INVALID_REQUEST_CURSOR',
  )

  requireEvidence(
    Number.isSafeInteger(limit)
    && limit >= 1
    && limit <= 200,
    'INVALID_REQUEST_LIMIT',
  )

  validateJsonTree(
    value,
    MAX_PAGE_BYTES,
  )

  requireEvidence(
    validatePageSchema(value),
    'PAGE_SCHEMA',
  )

  const page = value as ExecutionEventPage

  requireEvidence(
    page.executionId === expectedExecutionId,
    'PAGE_EXECUTION_ID',
  )

  requireEvidence(
    page.events.length <= limit,
    'PAGE_LIMIT',
  )

  const earliest =
    page.earliestAvailableSequence

  const latest =
    page.latestSequence

  requireEvidence(
    earliest - 1 <= latest,
    'REPLAY_BOUNDS',
  )

  requireEvidence(
    afterSequence >= earliest - 1
    && afterSequence <= latest,
    'REPLAY_CURSOR',
  )

  for (
    let index = 0;
    index < page.events.length;
    index++
  ) {
    const event = page.events[index]

    const expectedSequence =
      afterSequence + index + 1

    validateEventSemantics(event)

    requireEvidence(
      event.executionId === page.executionId,
      'EVENT_EXECUTION_ID',
    )

    requireEvidence(
      Number.isSafeInteger(expectedSequence)
      && event.eventSequence
        === expectedSequence
      && event.eventSequence <= latest,
      'EVENT_SEQUENCE',
    )
  }

  const end =
    afterSequence + page.events.length

  requireEvidence(
    Number.isSafeInteger(end)
    && page.nextAfterSequence === end,
    'REPLAY_NEXT_CURSOR',
  )

  requireEvidence(
    page.hasMore === (end < latest),
    'REPLAY_HAS_MORE',
  )

  requireEvidence(
    page.events.length > 0
    || end === latest,
    'REPLAY_EMPTY_PAGE',
  )

  return page
}

// ============================================================
// 9. Reproducibility and resource policy
// ============================================================

function validateResourceLimits(
  limits: ExecutionResourceLimits,
): void {
  requireEvidence(
    limits.maxArtifactFileBytes
      <= limits.maxArtifactBytes
    && limits.maxArtifactBytes
      <= limits.writableBytes,
    'ARTIFACT_LIMIT_ORDER',
  )

  requireEvidence(
    (limits.maxDatasetBytes === 0)
      === (limits.maxDatasetCount === 0),
    'DATASET_LIMIT_CONSISTENCY',
  )

  const artifactLimits = [
    limits.maxArtifactBytes,
    limits.maxArtifactFileBytes,
    limits.maxArtifactCount,
  ]

  requireEvidence(
    artifactLimits.every(value => value === 0)
    || artifactLimits.every(value => value > 0),
    'ARTIFACT_LIMIT_CONSISTENCY',
  )
}

function validateParameters(
  parameters: unknown,
): void {
  requireEvidence(
    jsonByteLength(parameters)
      <= MAX_PARAMETER_BYTES,
    'PARAMETER_BYTES',
  )

  const stack: Array<{
    value: unknown
    depth: number
  }> = [
    {
      value: parameters,
      depth: 0,
    },
  ]

  let nodes = 0

  while (stack.length > 0) {
    const current = stack.pop()!

    nodes++

    requireEvidence(
      nodes <= 2048,
      'PARAMETER_NODE_LIMIT',
    )

    requireEvidence(
      current.depth <= 16,
      'PARAMETER_DEPTH_LIMIT',
    )

    const value = current.value

    if (typeof value === 'string') {
      requireEvidence(
        byteLength(value) <= 8 * KIB,
        'PARAMETER_STRING_BYTES',
      )

      continue
    }

    if (Array.isArray(value)) {
      requireEvidence(
        value.length <= 128,
        'PARAMETER_CONTAINER_LIMIT',
      )

      for (const item of value) {
        stack.push({
          value: item,
          depth: current.depth + 1,
        })
      }

      continue
    }

    if (
      value !== null
      && typeof value === 'object'
    ) {
      const entries = Object.entries(value)

      requireEvidence(
        entries.length <= 128,
        'PARAMETER_CONTAINER_LIMIT',
      )

      for (const [key, child] of entries) {
        requireEvidence(
          byteLength(key) <= 128,
          'PARAMETER_KEY_BYTES',
        )

        stack.push({
          value: child,
          depth: current.depth + 1,
        })
      }
    }
  }
}

// ============================================================
// 10. Artifact validation
// ============================================================

function validateArtifacts(
  result: ExecutionResult,
  limits: ExecutionResourceLimits,
): void {
  const entries = result.artifacts.entries

  requireUnique(
    entries,
    artifact => artifact.artifactId,
    'ARTIFACT_ID_DUPLICATE',
  )

  const paths = new Set<string>()

  for (const artifact of entries) {
    const path = validatePortablePath(
      artifact.relativePath,
    )

    requireEvidence(
      !paths.has(path),
      'ARTIFACT_PATH_DUPLICATE',
    )

    requireEvidence(
      path !== 'quantdesk-results.json',
      'RESERVED_ARTIFACT',
    )

    paths.add(path)

    requireEvidence(
      artifact.sizeBytes
        <= limits.maxArtifactFileBytes,
      'ARTIFACT_FILE_BYTES',
    )

    requireEvidence(
      timestampLessOrEqual(
        result.submittedAt,
        artifact.createdAt,
      )
      && timestampLessOrEqual(
        artifact.createdAt,
        result.completedAt,
      ),
      'ARTIFACT_TIMESTAMP',
    )
  }

  for (const path of paths) {
    const segments = path.split('/')

    for (
      let index = 1;
      index < segments.length;
      index++
    ) {
      const parent = segments
        .slice(0, index)
        .join('/')

      requireEvidence(
        !paths.has(parent),
        'ARTIFACT_PATH_CONFLICT',
      )
    }
  }

  requireEvidence(
    entries.length <= limits.maxArtifactCount,
    'ARTIFACT_COUNT',
  )

  requireWithinBudget(
    entries.map(artifact => artifact.sizeBytes),

    limits.maxArtifactBytes,

    'ARTIFACT_BYTES',
  )
}

// ============================================================
// 11. Structured quantitative evidence
// ============================================================

function validateStructuredResults(
  result: ExecutionResult,
): void {
  const structured =
    result.structuredResults

  requireEvidence(
    jsonByteLength(structured)
      <= MAX_DESCRIPTOR_BYTES,
    'DESCRIPTOR_BYTES',
  )

  requireUnique(
    structured.metrics,
    metric => metric.metricId,
    'DUPLICATE_METRIC_ID',
  )

  requireUnique(
    structured.tables,
    table => table.tableId,
    'DUPLICATE_TABLE_ID',
  )

  requireUnique(
    structured.charts,
    chart => chart.chartId,
    'DUPLICATE_CHART_ID',
  )

  for (const metric of structured.metrics) {
    if (metric.currency !== undefined) {
      requireEvidence(
        metric.unit === metric.currency,
        'CURRENCY_UNIT',
      )
    }
  }

  const artifacts = new Map(
    result.artifacts.entries.map(
      artifact => [
        artifact.artifactId,
        artifact,
      ] as const,
    ),
  )

  for (const table of structured.tables) {
    requireUnique(
      table.columns ?? [],
      column => column.name,
      'DUPLICATE_COLUMN',
    )

    for (const column of table.columns ?? []) {
      if (column.currency !== undefined) {
        requireEvidence(
          column.unit === column.currency,
          'CURRENCY_UNIT',
        )
      }
    }

    const artifact = artifacts.get(
      table.artifactId,
    )

    requireEvidence(
      artifact !== undefined,
      'ARTIFACT_REFERENCE',
    )

    requireEvidence(
      artifact.mediaType === 'text/csv'
      || artifact.mediaType
        === 'application/vnd.apache.parquet',
      'ARTIFACT_MEDIA_TYPE',
    )
  }

  for (const chart of structured.charts) {
    const artifact = artifacts.get(
      chart.artifactId,
    )

    requireEvidence(
      artifact !== undefined,
      'ARTIFACT_REFERENCE',
    )

    requireEvidence(
      artifact.mediaType === 'image/png',
      'ARTIFACT_MEDIA_TYPE',
    )
  }
}

// ============================================================
// 12. Terminal execution evidence
// ============================================================

function validateResultSemantics(
  result: ExecutionResult,
): void {
  const reproducibility =
    result.reproducibility

  const limits =
    reproducibility.resources.limits

  validateResourceLimits(limits)

  validatePortablePath(
    reproducibility.source.entryPointPath,
  )

  validateParameters(
    reproducibility.parameters,
  )

  requireUnique(
    reproducibility.datasets,
    dataset => dataset.alias,
    'DATASET_ALIAS_DUPLICATE',
  )

  // Preserve exact ordering of all known process times.
  // Missing timestamps remain missing.

  requireTimestampOrder(
    result.submittedAt,

    result.process.startedAt,

    result.process.exitedAt,

    result.completedAt,
  )

  requireWithinBudget(
    [
      result.output.stdout.capturedBytes,

      result.output.stderr.capturedBytes,
    ],

    limits.maxOutputBytes,

    'OUTPUT_BYTES',
  )

  validateArtifacts(
    result,
    limits,
  )

  validateStructuredResults(result)

  requireUnique(
    result.diagnostics,
    diagnostic => diagnostic.diagnosticId,
    'DIAGNOSTIC_ID_DUPLICATE',
  )

  for (const diagnostic of result.diagnostics) {
    validateDiagnostic(diagnostic)
  }

  if (result.error !== undefined) {
    requireEvidence(
      byteLength(result.error.message)
        <= MAX_MESSAGE_BYTES,
      'ERROR_MESSAGE_BYTES',
    )

    if (result.error.field !== undefined) {
      requireEvidence(
        byteLength(result.error.field)
          <= MAX_FIELD_BYTES,
        'ERROR_FIELD_BYTES',
      )
    }
  }
}

// ============================================================
// 13. Public terminal result decoder
// ============================================================

export function decodeExecutionResult(
  value: unknown,
  expectedExecutionId: string,
): ExecutionResult {
  validateJsonTree(
    value,
    MAX_RESULT_BYTES,
  )

  requireEvidence(
    validateResultSchema(value),
    'RESULT_SCHEMA',
  )

  const result = value as ExecutionResult

  requireEvidence(
    result.executionId === expectedExecutionId,
    'RESULT_EXECUTION_ID',
  )

  validateResultSemantics(result)
  if (result.workspacePublication) {
    const publication = result.workspacePublication
    requireEvidence((['mvp-003','mvp-004'].includes(result.reproducibility.resources.policyVersion))
      && publication.workingDirectory === result.reproducibility.workingDirectory
      && encoder.encode(publication.workingDirectory).length <= 512
      && (result.state === 'SUCCEEDED' || publication.status === 'NOT_APPLICABLE'),
      'WORKSPACE_PUBLICATION_AUTHORITY')
  }

  return result
}

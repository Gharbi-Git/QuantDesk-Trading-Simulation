import {
  researchApi,
  ResearchApiError,
} from './researchApi'

import type {
  ResearchApiClient,
} from './researchApi'

import type {
  ResearchWorkspaceRevisionResponse,
} from './researchContracts'

// ============================================================
// 1. Public contracts
// ============================================================

export const REVISION_HISTORY_DEFAULT_LIMIT = 50

export const REVISION_HISTORY_MAX_LIMIT = 100

export interface ResearchRevisionQuery {
  limit?: number

  beforeRevisionNumber?: number
}

export interface ResearchRevisionPage {
  projectId: string

  currentRevisionId: string | null

  currentRevisionNumber: number

  items: ResearchWorkspaceRevisionResponse[]

  limit: number

  nextBeforeRevisionNumber: number | null

  hasMore: boolean
}

export type ResearchRevisionCatalogTransport = Pick<
  ResearchApiClient,
  'listRevisions'
>

type NormalizedRevisionQuery = {
  limit: number

  beforeRevisionNumber?: number
}

// ============================================================
// 2. Workspace archive limits
// ============================================================

const MAX_COMPRESSED_BYTES =
  8 * 1024 * 1024

const MAX_UNCOMPRESSED_BYTES =
  32 * 1024 * 1024

const MAX_ARCHIVE_ENTRIES = 512

const MAX_COMPRESSION_RATIO = 100

// ============================================================
// 3. Error and validation helpers
// ============================================================

function invalidRequest(
  message: string,
): never {
  throw new ResearchApiError(
    0,
    'INVALID_REVISION_HISTORY_REQUEST',
    message,
  )
}

function invalidResponse(
  message: string,
): never {
  throw new ResearchApiError(
    0,
    'INVALID_REVISION_HISTORY_RESPONSE',
    message,
  )
}

function isRecord(
  value: unknown,
): value is Record<string, unknown> {
  return (
    typeof value === 'object'
    && value !== null
    && !Array.isArray(value)
  )
}

function isGuid(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(
      value,
    )
    && value.toLowerCase()
      !== '00000000-0000-0000-0000-000000000000'
  )
}

function sameGuid(
  first: string,
  second: string,
): boolean {
  return (
    first.toLowerCase()
    === second.toLowerCase()
  )
}

function isIntegerInRange(
  value: unknown,

  minimum: number,

  maximum: number =
    Number.MAX_SAFE_INTEGER,
): value is number {
  return (
    typeof value === 'number'
    && Number.isSafeInteger(value)
    && value >= minimum
    && value <= maximum
  )
}

function isArchiveDigest(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && /^sha256:[0-9a-f]{64}$/.test(value)
  )
}

function isUtcTimestamp(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(
      value,
    )
    && Number.isFinite(Date.parse(value))
  )
}

// ============================================================
// 4. Normalize pagination requests
// ============================================================

function normalizeQuery(
  query: ResearchRevisionQuery,
): NormalizedRevisionQuery {
  const limit =
    query.limit
    ?? REVISION_HISTORY_DEFAULT_LIMIT

  if (
    !isIntegerInRange(
      limit,
      1,
      REVISION_HISTORY_MAX_LIMIT,
    )
  ) {
    return invalidRequest(
      'Revision history limit must be between 1 and 100.',
    )
  }

  const beforeRevisionNumber =
    query.beforeRevisionNumber

  if (
    beforeRevisionNumber !== undefined
    && !isIntegerInRange(
      beforeRevisionNumber,
      1,
    )
  ) {
    return invalidRequest(
      'The revision history cursor must be a positive safe integer.',
    )
  }

  return beforeRevisionNumber === undefined
    ? {
        limit,
      }
    : {
        limit,

        beforeRevisionNumber,
      }
}

// ============================================================
// 5. Validate revision metadata
// ============================================================

function decodeRevision(
  value: unknown,

  expectedProjectId: string,
): ResearchWorkspaceRevisionResponse {
  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid workspace revision metadata.',
    )
  }

  const {
    id,
    projectId,
    revisionNumber,
    formatVersion,
    archiveDigest,
    compressedSizeBytes,
    uncompressedSizeBytes,
    entryCount,
    createdAtUtc,
  } = value

  // ----------------------------------------------------------
  // Revision and project identity
  // ----------------------------------------------------------

  if (!isGuid(id)) {
    return invalidResponse(
      'Invalid workspace revision identifier.',
    )
  }

  if (
    !isGuid(projectId)
    || !sameGuid(
      projectId,
      expectedProjectId,
    )
  ) {
    return invalidResponse(
      'The workspace revision belongs to a different project.',
    )
  }

  if (
    !isIntegerInRange(
      revisionNumber,
      1,
    )
  ) {
    return invalidResponse(
      'Invalid workspace revision number.',
    )
  }

  // ----------------------------------------------------------
  // Source archive metadata
  // ----------------------------------------------------------

  if (formatVersion !== '1.0' && formatVersion !== '2.0') {
    return invalidResponse(
      'Unsupported workspace archive format.',
    )
  }

  if (!isArchiveDigest(archiveDigest)) {
    return invalidResponse(
      'Invalid workspace archive digest.',
    )
  }

  if (
    !isIntegerInRange(
      compressedSizeBytes,
      1,
      MAX_COMPRESSED_BYTES,
    )
  ) {
    return invalidResponse(
      'Invalid compressed archive size.',
    )
  }

  if (
    !isIntegerInRange(
      uncompressedSizeBytes,
      1,
      MAX_UNCOMPRESSED_BYTES,
    )
  ) {
    return invalidResponse(
      'Invalid uncompressed archive size.',
    )
  }

  if (
    uncompressedSizeBytes
    > compressedSizeBytes
      * MAX_COMPRESSION_RATIO
  ) {
    return invalidResponse(
      'Invalid workspace archive compression ratio.',
    )
  }

  if (
    !isIntegerInRange(
      entryCount,
      1,
      MAX_ARCHIVE_ENTRIES,
    )
  ) {
    return invalidResponse(
      'Invalid workspace archive entry count.',
    )
  }

  if (!isUtcTimestamp(createdAtUtc)) {
    return invalidResponse(
      'Invalid workspace revision timestamp.',
    )
  }

  // Return an independent metadata object.
  // Source bytes are deliberately not included.

  return {
    id,

    projectId,

    revisionNumber,

    formatVersion,

    archiveDigest,

    compressedSizeBytes,

    uncompressedSizeBytes,

    entryCount,

    createdAtUtc,
  }
}

// ============================================================
// 6. Decode and validate a revision history page
// ============================================================

export function decodeResearchRevisionPage(
  value: unknown,

  expectedProjectId: string,

  query: ResearchRevisionQuery = {},
): ResearchRevisionPage {
  if (!isGuid(expectedProjectId)) {
    return invalidRequest(
      'Invalid research project identifier.',
    )
  }

  const requested =
    normalizeQuery(query)

  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid revision history page.',
    )
  }

  const {
    projectId,
    currentRevisionId,
    currentRevisionNumber,
    limit,
    nextBeforeRevisionNumber,
    hasMore,
  } = value

  // ----------------------------------------------------------
  // Project identity
  // ----------------------------------------------------------

  if (
    !isGuid(projectId)
    || !sameGuid(
      projectId,
      expectedProjectId,
    )
  ) {
    return invalidResponse(
      'The revision history belongs to a different project.',
    )
  }

  // ----------------------------------------------------------
  // Current committed revision
  // ----------------------------------------------------------

  if (
    !isIntegerInRange(
      currentRevisionNumber,
      0,
    )
  ) {
    return invalidResponse(
      'Invalid current revision number.',
    )
  }

  if (
    currentRevisionId !== null
    && !isGuid(currentRevisionId)
  ) {
    return invalidResponse(
      'Invalid current revision identifier.',
    )
  }

  if (
    (currentRevisionNumber === 0)
    !== (currentRevisionId === null)
  ) {
    return invalidResponse(
      'The current revision identity is inconsistent.',
    )
  }

  // ----------------------------------------------------------
  // Page size and metadata
  // ----------------------------------------------------------

  if (
    !isIntegerInRange(
      limit,
      1,
      REVISION_HISTORY_MAX_LIMIT,
    )
    || limit !== requested.limit
  ) {
    return invalidResponse(
      'The revision history page limit is inconsistent.',
    )
  }

  if (
    !Array.isArray(value.items)
    || value.items.length > limit
  ) {
    return invalidResponse(
      'Invalid revision history item collection.',
    )
  }

  if (typeof hasMore !== 'boolean') {
    return invalidResponse(
      'Invalid revision history pagination state.',
    )
  }

  if (
    nextBeforeRevisionNumber !== null
    && !isIntegerInRange(
      nextBeforeRevisionNumber,
      1,
    )
  ) {
    return invalidResponse(
      'Invalid next revision history cursor.',
    )
  }

  // ----------------------------------------------------------
  // Individual revisions
  // ----------------------------------------------------------

  const items =
    value.items.map(
      (item) =>
        decodeRevision(
          item,
          projectId,
        ),
    )

  const identifiers =
    new Set<string>()

  let previousNumber =
    Number.POSITIVE_INFINITY

  for (const revision of items) {
    const identifier =
      revision.id.toLowerCase()

    if (identifiers.has(identifier)) {
      return invalidResponse(
        'Duplicate workspace revision identifier.',
      )
    }

    identifiers.add(identifier)

    // Strict descending order prevents duplicate
    // revision numbers within the same page.

    if (
      revision.revisionNumber
      >= previousNumber
    ) {
      return invalidResponse(
        'Workspace revisions must be ordered newest first.',
      )
    }

    previousNumber =
      revision.revisionNumber

    // The backend bounds the query using the
    // current revision observed during its read.

    if (
      revision.revisionNumber
      > currentRevisionNumber
    ) {
      return invalidResponse(
        'A historical revision exceeds the current project revision.',
      )
    }

    // Cursor pagination is exclusive.

    if (
      requested.beforeRevisionNumber
        !== undefined
      && revision.revisionNumber
        >= requested.beforeRevisionNumber
    ) {
      return invalidResponse(
        'A revision violates the exclusive pagination cursor.',
      )
    }

    const isCurrentNumber =
      revision.revisionNumber
      === currentRevisionNumber

    const isCurrentId =
      currentRevisionId !== null
      && sameGuid(
        revision.id,
        currentRevisionId,
      )

    if (isCurrentNumber !== isCurrentId) {
      return invalidResponse(
        'The current workspace revision does not match its metadata.',
      )
    }
  }

  // ----------------------------------------------------------
  // Validate the first-page boundary
  // ----------------------------------------------------------

  const includesCurrentRevision =
    currentRevisionNumber > 0
    && (
      requested.beforeRevisionNumber === undefined
      || requested.beforeRevisionNumber
        > currentRevisionNumber
    )

  if (
    includesCurrentRevision
    && items[0]?.revisionNumber
      !== currentRevisionNumber
  ) {
    return invalidResponse(
      'The current workspace revision is missing from history.',
    )
  }

  // ----------------------------------------------------------
  // Empty workspace
  // ----------------------------------------------------------

  if (
    currentRevisionNumber === 0
    && items.length !== 0
  ) {
    return invalidResponse(
      'A project without revisions cannot contain revision history.',
    )
  }

  // ----------------------------------------------------------
  // Validate the next-page cursor
  // ----------------------------------------------------------

  if (
    hasMore
    !== (nextBeforeRevisionNumber !== null)
  ) {
    return invalidResponse(
      'The revision history cursor and pagination state are inconsistent.',
    )
  }

  if (hasMore) {
    const lastRevision =
      items[items.length - 1]

    if (
      items.length !== limit
      || !lastRevision
      || lastRevision.revisionNumber <= 1
      || nextBeforeRevisionNumber
        !== lastRevision.revisionNumber
    ) {
      return invalidResponse(
        'Invalid next-page revision boundary.',
      )
    }
  }

  return {
    projectId,

    currentRevisionId,

    currentRevisionNumber,

    items,

    limit,

    nextBeforeRevisionNumber,

    hasMore,
  }
}

// ============================================================
// 7. Revision history presentation helpers
// ============================================================

export function isCurrentResearchRevision(
  page: ResearchRevisionPage,

  revision: ResearchWorkspaceRevisionResponse,
): boolean {
  return (
    page.currentRevisionId !== null
    && sameGuid(
      page.projectId,
      revision.projectId,
    )
    && sameGuid(
      page.currentRevisionId,
      revision.id,
    )
    && page.currentRevisionNumber
      === revision.revisionNumber
  )
}

// ============================================================
// 8. Backend revision catalog adapter
// ============================================================

export function createResearchRevisionCatalog(
  api: ResearchRevisionCatalogTransport =
    researchApi,
) {
  /**
   * Load one authoritative revision history page.
   *
   * Only metadata is retrieved. Historical source
   * is loaded separately when the user inspects
   * a specific revision.
   */
  async function listPage(
    projectId: string,

    query: ResearchRevisionQuery = {},

    signal?: AbortSignal,
  ): Promise<ResearchRevisionPage> {
    if (!isGuid(projectId)) {
      return invalidRequest(
        'Invalid research project identifier.',
      )
    }

    const normalized =
      normalizeQuery(query)

    signal?.throwIfAborted()

    const response =
      await api.listRevisions(
        projectId,

        normalized,

        signal,
      )

    signal?.throwIfAborted()

    return decodeResearchRevisionPage(
      response,

      projectId,

      normalized,
    )
  }

  /**
   * Retrieve the next page using the exclusive
   * cursor returned by the previous page.
   *
   * Returns null if no additional page exists.
   */
  async function listNext(
    previous: ResearchRevisionPage,

    signal?: AbortSignal,
  ): Promise<ResearchRevisionPage | null> {
    signal?.throwIfAborted()

    if (!previous.hasMore) {
      return null
    }

    if (
      !isIntegerInRange(
        previous.nextBeforeRevisionNumber,
        1,
      )
    ) {
      return invalidRequest(
        'The previous revision page has no valid continuation cursor.',
      )
    }

    return listPage(
      previous.projectId,

      {
        limit: previous.limit,

        beforeRevisionNumber:
          previous.nextBeforeRevisionNumber,
      },

      signal,
    )
  }

  return {
    listPage,

    listNext,
  }
}

// ============================================================
// 9. Public adapter type and singleton
// ============================================================

export type ResearchRevisionCatalog =
  ReturnType<typeof createResearchRevisionCatalog>

export const researchRevisionCatalog =
  createResearchRevisionCatalog()
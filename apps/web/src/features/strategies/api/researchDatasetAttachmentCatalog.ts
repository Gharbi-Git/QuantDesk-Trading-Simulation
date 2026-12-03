import {
  researchApi,
  ResearchApiError,
} from './researchApi'

// ============================================================
// 1. Dataset attachment contracts
// ============================================================

export const DATASET_FORMATS = [
  'csv',
  'parquet',
] as const

export type DatasetFormat =
  typeof DATASET_FORMATS[number]

export const DATASET_ATTACHMENT_LIMIT = 32

export const DATASET_ALIAS_MAX_LENGTH = 64

export const DATASET_IDENTIFIER_MAX_LENGTH = 128

export interface DatasetAttachmentDraft {
  datasetId: string

  datasetVersion: string

  alias: string

  format: DatasetFormat
}

export interface DatasetAttachment
  extends DatasetAttachmentDraft {
  id: string

  projectId: string

  logicalFileName: string

  createdAtUtc: string
}

export interface DatasetAttachmentList {
  projectId: string

  items: DatasetAttachment[]
}

// Keep HTTP transport separate from domain validation.

export interface ResearchDatasetAttachmentTransport {
  listDatasetAttachments(
    projectId: string,

    signal?: AbortSignal,
  ): Promise<unknown>

  getDatasetAttachment(
    projectId: string,

    attachmentId: string,

    signal?: AbortSignal,
  ): Promise<unknown>

  createDatasetAttachment(
    projectId: string,

    request: DatasetAttachmentDraft,
  ): Promise<unknown>

  deleteDatasetAttachment(
    projectId: string,

    attachmentId: string,
  ): Promise<unknown>
}

// ============================================================
// 2. Validation helpers
// ============================================================

function invalidRequest(message: string): never {
  throw new ResearchApiError(
    0,
    'INVALID_DATASET_ATTACHMENT_REQUEST',
    message,
  )
}

function invalidResponse(message: string): never {
  throw new ResearchApiError(
    0,
    'INVALID_DATASET_ATTACHMENT_RESPONSE',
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
    && value.length === 36
    && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i
      .test(value)
    && value.toLowerCase()
      !== '00000000-0000-0000-0000-000000000000'
  )
}

function sameId(
  first: string,
  second: string,
): boolean {
  return (
    first.toLowerCase()
    === second.toLowerCase()
  )
}

export function isDatasetIdentifier(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length > 0
    && value.length <= DATASET_IDENTIFIER_MAX_LENGTH
    && !/[^A-Za-z0-9_.:-]/.test(value)
  )
}

export function isDatasetVersion(
  value: unknown,
): value is string {
  // Match the backend's ordinal comparison.
  // Do not silently normalize dataset versions.

  return (
    isDatasetIdentifier(value)
    && value !== 'latest'
  )
}

export function isDatasetAlias(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length >= 1
    && value.length <= DATASET_ALIAS_MAX_LENGTH
    && /^[a-z]/.test(value)
    && !/[^a-z0-9_]/.test(value)
  )
}

export function isDatasetFormat(
  value: unknown,
): value is DatasetFormat {
  return (
    value === 'csv'
    || value === 'parquet'
  )
}

function isUtcTimestamp(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.trim() === value
    && /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/
      .test(value)
    && Number.isFinite(Date.parse(value))
  )
}

function validateProjectId(
  projectId: string,
): void {
  if (!isGuid(projectId)) {
    invalidRequest(
      'Invalid research project identifier.',
    )
  }
}

function validateAttachmentId(
  attachmentId: string,
): void {
  if (!isGuid(attachmentId)) {
    invalidRequest(
      'Invalid dataset attachment identifier.',
    )
  }
}

// ============================================================
// 3. Attachment draft validation
// ============================================================

export function getDatasetLogicalFileName(
  alias: string,

  format: DatasetFormat,
): string {
  if (!isDatasetAlias(alias)) {
    return invalidRequest(
      'Invalid dataset alias.',
    )
  }

  if (!isDatasetFormat(format)) {
    return invalidRequest(
      'Unsupported dataset format.',
    )
  }

  return `${alias}.${format}`
}

export function validateDatasetAttachmentDraft(
  value: unknown,
): DatasetAttachmentDraft {
  if (!isRecord(value)) {
    return invalidRequest(
      'Invalid dataset attachment request.',
    )
  }

  const {
    datasetId,
    datasetVersion,
    alias,
    format,
  } = value

  if (!isDatasetIdentifier(datasetId)) {
    return invalidRequest(
      'Dataset identifiers must contain 1 to 128 valid ASCII identifier characters.',
    )
  }

  if (!isDatasetVersion(datasetVersion)) {
    return invalidRequest(
      'An explicit immutable dataset version is required.',
    )
  }

  if (!isDatasetAlias(alias)) {
    return invalidRequest(
      'Dataset aliases must start with a lowercase letter and contain only lowercase letters, digits and underscores.',
    )
  }

  if (!isDatasetFormat(format)) {
    return invalidRequest(
      'Dataset format must be csv or parquet.',
    )
  }

  // Whitelist request properties.
  //
  // Never transmit unknown UI metadata, physical
  // storage paths or client-supplied authorization.

  return {
    datasetId,
    datasetVersion,
    alias,
    format,
  }
}

// ============================================================
// 4. Decode an immutable attachment
// ============================================================

export function decodeDatasetAttachment(
  value: unknown,

  expectedProjectId: string,

  expectedAttachmentId?: string,
): DatasetAttachment {
  validateProjectId(expectedProjectId)

  if (expectedAttachmentId !== undefined) {
    validateAttachmentId(
      expectedAttachmentId,
    )
  }

  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid dataset attachment metadata.',
    )
  }

  const {
    id,
    projectId,
    datasetId,
    datasetVersion,
    alias,
    format,
    logicalFileName,
    createdAtUtc,
  } = value

  if (!isGuid(id)) {
    return invalidResponse(
      'Invalid dataset attachment identifier.',
    )
  }

  if (
    expectedAttachmentId !== undefined
    && !sameId(id, expectedAttachmentId)
  ) {
    return invalidResponse(
      'The server returned a different dataset attachment.',
    )
  }

  if (
    !isGuid(projectId)
    || !sameId(
      projectId,
      expectedProjectId,
    )
  ) {
    return invalidResponse(
      'The dataset attachment belongs to another project.',
    )
  }

  if (!isDatasetIdentifier(datasetId)) {
    return invalidResponse(
      'Invalid dataset identifier.',
    )
  }

  if (!isDatasetVersion(datasetVersion)) {
    return invalidResponse(
      'Invalid immutable dataset version.',
    )
  }

  if (!isDatasetAlias(alias)) {
    return invalidResponse(
      'Invalid dataset alias.',
    )
  }

  if (!isDatasetFormat(format)) {
    return invalidResponse(
      'Unsupported dataset format.',
    )
  }

  const expectedFileName =
    getDatasetLogicalFileName(
      alias,
      format,
    )

  if (logicalFileName !== expectedFileName) {
    return invalidResponse(
      'The dataset logical filename does not match its alias and format.',
    )
  }

  if (!isUtcTimestamp(createdAtUtc)) {
    return invalidResponse(
      'Invalid dataset attachment creation timestamp.',
    )
  }

  return {
    id,
    projectId,
    datasetId,
    datasetVersion,
    alias,
    format,

    logicalFileName: expectedFileName,

    createdAtUtc,
  }
}

// ============================================================
// 5. Decode the complete attachment collection
// ============================================================

export function decodeDatasetAttachmentList(
  value: unknown,

  expectedProjectId: string,
): DatasetAttachmentList {
  validateProjectId(expectedProjectId)

  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid dataset attachment catalog.',
    )
  }

  const { projectId } = value

  if (
    !isGuid(projectId)
    || !sameId(
      projectId,
      expectedProjectId,
    )
  ) {
    return invalidResponse(
      'The dataset attachment catalog belongs to another project.',
    )
  }

  if (
    !Array.isArray(value.items)
    || value.items.length
      > DATASET_ATTACHMENT_LIMIT
  ) {
    return invalidResponse(
      'Invalid dataset attachment collection.',
    )
  }

  const ids = new Set<string>()

  const aliases = new Set<string>()

  const items = value.items.map((item) => {
    const attachment =
      decodeDatasetAttachment(
        item,
        projectId,
      )

    const id =
      attachment.id.toLowerCase()

    if (ids.has(id)) {
      return invalidResponse(
        'Duplicate dataset attachment identifier.',
      )
    }

    if (aliases.has(attachment.alias)) {
      return invalidResponse(
        `Duplicate dataset alias: ${attachment.alias}.`,
      )
    }

    ids.add(id)

    aliases.add(attachment.alias)

    return attachment
  })

  return {
    projectId,
    items,
  }
}

// ============================================================
// 6. Catalog utilities
// ============================================================

export function findDatasetAttachment(
  catalog: DatasetAttachmentList,

  attachmentId: string,
): DatasetAttachment | null {
  return (
    catalog.items.find(
      (attachment) =>
        sameId(
          attachment.id,
          attachmentId,
        ),
    ) ?? null
  )
}

export function isDatasetAliasAvailable(
  catalog: DatasetAttachmentList,

  alias: string,
): boolean {
  return (
    isDatasetAlias(alias)
    && !catalog.items.some(
      (attachment) =>
        attachment.alias === alias,
    )
  )
}

export function canAddDatasetAttachment(
  catalog: DatasetAttachmentList,
): boolean {
  return (
    catalog.items.length
    < DATASET_ATTACHMENT_LIMIT
  )
}

// ============================================================
// 7. Validate mutation confirmations
// ============================================================

function assertMatchesDraft(
  attachment: DatasetAttachment,

  draft: DatasetAttachmentDraft,
): void {
  if (
    attachment.datasetId !== draft.datasetId
    || attachment.datasetVersion
      !== draft.datasetVersion
    || attachment.alias !== draft.alias
    || attachment.format !== draft.format
  ) {
    invalidResponse(
      'The server confirmed a different dataset attachment.',
    )
  }
}

// ============================================================
// 8. Authenticated HTTP adapter
// ============================================================

export function createResearchDatasetAttachmentCatalog(
  api: ResearchDatasetAttachmentTransport =
    researchApi,
) {
  async function list(
    projectId: string,

    signal?: AbortSignal,
  ): Promise<DatasetAttachmentList> {
    validateProjectId(projectId)

    signal?.throwIfAborted()

    const response =
      await api.listDatasetAttachments(
        projectId,
        signal,
      )

    signal?.throwIfAborted()

    return decodeDatasetAttachmentList(
      response,
      projectId,
    )
  }

  async function get(
    projectId: string,

    attachmentId: string,

    signal?: AbortSignal,
  ): Promise<DatasetAttachment> {
    validateProjectId(projectId)

    validateAttachmentId(attachmentId)

    signal?.throwIfAborted()

    const response =
      await api.getDatasetAttachment(
        projectId,
        attachmentId,
        signal,
      )

    signal?.throwIfAborted()

    return decodeDatasetAttachment(
      response,
      projectId,
      attachmentId,
    )
  }

  async function create(
    projectId: string,

    request: DatasetAttachmentDraft,
  ): Promise<DatasetAttachment> {
    validateProjectId(projectId)

    const draft =
      validateDatasetAttachmentDraft(
        request,
      )

    // Authorization remains entirely server-side.
    //
    // A syntactically valid dataset identifier
    // does not imply that the dataset exists
    // or that the user is authorized to access it.

    const response =
      await api.createDatasetAttachment(
        projectId,
        draft,
      )

    const attachment =
      decodeDatasetAttachment(
        response,
        projectId,
      )

    assertMatchesDraft(
      attachment,
      draft,
    )

    return attachment
  }

  async function remove(
    projectId: string,

    attachmentId: string,
  ): Promise<void> {
    validateProjectId(projectId)

    validateAttachmentId(attachmentId)

    // Attachments are immutable, so no expectedVersion
    // or expected workspace revision is necessary.

    await api.deleteDatasetAttachment(
      projectId,
      attachmentId,
    )
  }

  return {
    list,
    get,
    create,
    remove,
  }
}

// ============================================================
// 9. Public adapter
// ============================================================

export type ResearchDatasetAttachmentCatalog =
  ReturnType<
    typeof createResearchDatasetAttachmentCatalog
  >

export const researchDatasetAttachmentCatalog =
  createResearchDatasetAttachmentCatalog()
import type {
  CreateResearchDatasetAttachmentRequest,
  CreateResearchProjectRequest,
  CreateResearchRunConfigurationRequest,
  DeleteResearchProjectQuery,
  DeleteResearchRunConfigurationQuery,
  HistoricalResearchWorkspaceResponse,
  RenameResearchProjectRequest,
  ResearchBlueprintCatalogResponse,
  ResearchBlueprintIdentifier,
  ResearchBlueprintResponse,
  ResearchDatasetAttachmentListResponse,
  ResearchDatasetAttachmentResponse,
  ResearchGuid,
  ResearchProjectListQuery,
  ResearchProjectPageResponse,
  ResearchProjectResponse,
  ResearchRunConfigurationListResponse,
  ResearchRunConfigurationResponse,
  ResearchRunConfigurationViewResponse,
  ResearchWorkspaceHistoryQuery,
  ResearchWorkspaceHistoryResponse,
  ResearchWorkspaceResponse,
  ResearchWorkspaceSaveResponse,
  SaveResearchWorkspaceRequest,
  UpdateResearchRunConfigurationRequest,
} from './researchContracts'

// ============================================================
// 1. HTTP transport configuration
// ============================================================

const RESEARCH_BASE_PATH = '/api/research'
const PROJECTS_PATH = `${RESEARCH_BASE_PATH}/projects`
const BLUEPRINTS_PATH = `${RESEARCH_BASE_PATH}/blueprints`

const CSRF_PATH = '/api/auth/csrf'
const CSRF_HEADER = 'X-CSRF-TOKEN'

type HttpMethod =
  | 'GET'
  | 'POST'
  | 'PUT'
  | 'PATCH'
  | 'DELETE'

type FetchImplementation = typeof fetch

type QueryValue =
  | string
  | number
  | undefined

interface RequestOptions {
  method: HttpMethod
  body?: unknown
  signal?: AbortSignal
  expectedStatus: number
}

// ============================================================
// 2. Structured client errors
// ============================================================

export class ResearchApiError extends Error {
  readonly status: number
  readonly code: string

  constructor(
    status: number,
    code: string,
    message: string,
    cause?: unknown,
  ) {
    super(message, { cause })

    this.name = 'ResearchApiError'
    this.status = status
    this.code = code
  }

  get isUnauthorized(): boolean {
    return this.status === 401
  }

  get isForbidden(): boolean {
    return this.status === 403
  }

  get isNotFound(): boolean {
    return this.status === 404
  }

  get isConflict(): boolean {
    return this.status === 409
  }

  get isPayloadTooLarge(): boolean {
    return this.status === 413
  }

  get isNetworkError(): boolean {
    return this.status === 0
      && this.code === 'NETWORK_ERROR'
  }
}

// ============================================================
// 3. Internal helpers
// ============================================================

function isRecord(
  value: unknown,
): value is Record<string, unknown> {
  return (
    typeof value === 'object'
    && value !== null
    && !Array.isArray(value)
  )
}

function isAbortError(error: unknown): boolean {
  return (
    isRecord(error)
    && error.name === 'AbortError'
  )
}

function isJsonResponse(response: Response): boolean {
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

function encodePathSegment(value: string): string {
  if (
    typeof value !== 'string'
    || value.trim().length === 0
    || value === '.'
    || value === '..'
  ) {
    throw new ResearchApiError(
      0,
      'INVALID_CLIENT_ARGUMENT',
      'A valid resource identifier is required.',
    )
  }

  return encodeURIComponent(value)
}

function assertSafeInteger(
  value: number,
  field: string,
): number {
  if (!Number.isSafeInteger(value) || value < 0) {
    throw new ResearchApiError(
      0,
      'INVALID_CLIENT_ARGUMENT',
      `${field} must be a non-negative safe integer.`,
    )
  }

  return value
}

function withQuery(
  path: string,
  values: Record<string, QueryValue>,
): string {
  const query = new URLSearchParams()

  for (const [key, value] of Object.entries(values)) {
    if (value === undefined) {
      continue
    }

    if (typeof value === 'number') {
      assertSafeInteger(value, key)
    }

    query.set(key, String(value))
  }

  const serialized = query.toString()

  return serialized
    ? `${path}?${serialized}`
    : path
}

function projectPath(projectId: ResearchGuid): string {
  return `${PROJECTS_PATH}/${encodePathSegment(projectId)}`
}

function workspacePath(projectId: ResearchGuid): string {
  return `${projectPath(projectId)}/workspace`
}

function revisionsPath(projectId: ResearchGuid): string {
  return `${projectPath(projectId)}/revisions`
}

function runConfigurationsPath(
  projectId: ResearchGuid,
): string {
  return `${projectPath(projectId)}/run-configurations`
}

function datasetAttachmentsPath(
  projectId: ResearchGuid,
): string {
  return `${projectPath(projectId)}/dataset-attachments`
}

// ============================================================
// 4. HTTP response validation
// ============================================================

/**
 * These numeric metadata fields correspond to integer values
 * in the backend HTTP contracts.
 *
 * Unsafe integers must not be used as concurrency tokens
 * or revision numbers.
 *
 * User-defined JSON parameters are deliberately excluded
 * from this validation.
 */
const INTEGER_METADATA_FIELDS = [
  'version',
  'revisionNumber',
  'currentRevisionNumber',
  'nextBeforeRevisionNumber',
  'compressedSizeBytes',
  'uncompressedSizeBytes',
  'entryCount',
  'offset',
  'limit',
] as const

const NESTED_METADATA_FIELDS = [
  'project',
  'revision',
  'configuration',
] as const

function validateResponseMetadata(
  value: unknown,
  status: number,
): void {
  if (!isRecord(value)) {
    return
  }

  for (const field of INTEGER_METADATA_FIELDS) {
    const fieldValue = value[field]

    if (
      fieldValue === undefined
      || fieldValue === null
    ) {
      continue
    }

    // Blueprint definitions use string versions such as "1.0".
    if (
      field === 'version'
      && typeof fieldValue === 'string'
      && typeof value.identifier === 'string'
    ) {
      continue
    }

    if (
      typeof fieldValue !== 'number'
      || !Number.isSafeInteger(fieldValue)
      || fieldValue < 0
    ) {
      throw new ResearchApiError(
        status,
        'INVALID_RESPONSE_METADATA',
        `The server returned an invalid integer for ${field}.`,
      )
    }
  }

  for (const field of NESTED_METADATA_FIELDS) {
    validateResponseMetadata(value[field], status)
  }

  if (Array.isArray(value.items)) {
    for (const item of value.items) {
      validateResponseMetadata(item, status)
    }
  }
}

function fallbackHttpCode(status: number): string {
  switch (status) {
    case 400:
      return 'BAD_REQUEST'

    case 401:
      return 'UNAUTHORIZED'

    case 403:
      return 'FORBIDDEN'

    case 404:
      return 'NOT_FOUND'

    case 409:
      return 'CONFLICT'

    case 413:
      return 'PAYLOAD_TOO_LARGE'

    case 415:
      return 'UNSUPPORTED_MEDIA_TYPE'

    case 422:
      return 'UNPROCESSABLE_ENTITY'

    default:
      return `HTTP_${status}`
  }
}

async function readHttpError(
  response: Response,
  signal?: AbortSignal,
): Promise<ResearchApiError> {
  const fallbackCode =
    fallbackHttpCode(response.status)

  const fallbackMessage =
    `Research API request failed: HTTP ${response.status}.`

  let payload: unknown

  if (isJsonResponse(response)) {
    try {
      payload = await response.json()
    } catch (error) {
      if (signal?.aborted || isAbortError(error)) {
        throw error
      }

      // Authentication middleware and reverse proxies
      // may not return a valid Research API error body.
    }
  }

  const code =
    isRecord(payload)
    && typeof payload.code === 'string'
    && payload.code.trim().length > 0
      ? payload.code
      : fallbackCode

  const message =
    isRecord(payload)
    && typeof payload.error === 'string'
    && payload.error.trim().length > 0
      ? payload.error
      : fallbackMessage

  return new ResearchApiError(
    response.status,
    code,
    message,
  )
}

async function readJsonResponse(
  response: Response,
  signal?: AbortSignal,
): Promise<Record<string, unknown>> {
  if (!isJsonResponse(response)) {
    throw new ResearchApiError(
      response.status,
      'INVALID_RESPONSE_CONTENT_TYPE',
      'The server did not return a JSON response.',
    )
  }

  let payload: unknown

  try {
    payload = await response.json()
  } catch (error) {
    if (signal?.aborted || isAbortError(error)) {
      throw error
    }

    throw new ResearchApiError(
      response.status,
      'INVALID_JSON_RESPONSE',
      'The server returned malformed JSON.',
      error,
    )
  }

  if (!isRecord(payload)) {
    throw new ResearchApiError(
      response.status,
      'INVALID_RESPONSE_BODY',
      'The server returned an unexpected response body.',
    )
  }

  return payload
}

// ============================================================
// 5. API client factory
// ============================================================

/**
 * A fetch implementation can be injected for isolated tests.
 *
 * Production requests use the browser's native fetch and
 * the existing QuantDesk BFF session.
 */
export function createResearchApiClient(
  fetchImplementation: FetchImplementation =
    (input, init) => globalThis.fetch(input, init),
) {
  // ----------------------------------------------------------
  // Execute a request without automatically retrying it.
  // ----------------------------------------------------------

  async function send(
    path: string,
    init: RequestInit,
  ): Promise<Response> {
    init.signal?.throwIfAborted()

    try {
      return await fetchImplementation(path, {
        ...init,
        credentials: 'same-origin',
        cache: 'no-store',
        redirect: 'error',
      })
    } catch (error) {
      if (
        init.signal?.aborted
        || isAbortError(error)
      ) {
        throw error
      }

      throw new ResearchApiError(
        0,
        'NETWORK_ERROR',
        'Unable to communicate with the QuantDesk server.',
        error,
      )
    }
  }

  // ----------------------------------------------------------
  // Obtain an antiforgery token for an authenticated mutation.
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
      throw await readHttpError(response, signal)
    }

    if (response.status !== 200) {
      throw new ResearchApiError(
        response.status,
        'UNEXPECTED_HTTP_STATUS',
        'The CSRF endpoint returned an unexpected status.',
      )
    }

    const payload =
      await readJsonResponse(response, signal)

    const token = payload.csrfToken

    if (
      typeof token !== 'string'
      || token.trim().length === 0
      || token.includes(',')
      || /[\r\n]/.test(token)
    ) {
      throw new ResearchApiError(
        response.status,
        'INVALID_CSRF_TOKEN',
        'The server did not return a valid CSRF token.',
      )
    }

    return token
  }

  // ----------------------------------------------------------
  // Prepare authenticated Research API requests.
  // ----------------------------------------------------------

  async function sendRequest(
    path: string,
    options: RequestOptions,
  ): Promise<Response> {
    options.signal?.throwIfAborted()

    const headers = new Headers({
      Accept: 'application/json',
    })

    let body: string | undefined

    if (options.body !== undefined) {
      headers.set(
        'Content-Type',
        'application/json',
      )

      try {
        body = JSON.stringify(options.body)
      } catch (error) {
        throw new ResearchApiError(
          0,
          'INVALID_REQUEST_BODY',
          'The request could not be serialized as JSON.',
          error,
        )
      }

      if (body === undefined) {
        throw new ResearchApiError(
          0,
          'INVALID_REQUEST_BODY',
          'The request body is not valid JSON.',
        )
      }
    }

    if (options.method !== 'GET') {
      const token =
        await getCsrfToken(options.signal)

      headers.set(CSRF_HEADER, token)
    }

    const response = await send(path, {
      method: options.method,
      headers,
      body,
      signal: options.signal,
    })

    if (!response.ok) {
      throw await readHttpError(
        response,
        options.signal,
      )
    }

    if (response.status !== options.expectedStatus) {
      throw new ResearchApiError(
        response.status,
        'UNEXPECTED_HTTP_STATUS',
        `Expected HTTP ${options.expectedStatus}, received HTTP ${response.status}.`,
      )
    }

    return response
  }

  async function requestJson<T>(
    path: string,
    options: RequestOptions,
  ): Promise<T> {
    const response =
      await sendRequest(path, options)

    const payload =
      await readJsonResponse(
        response,
        options.signal,
      )

    validateResponseMetadata(
      payload,
      response.status,
    )

    // The backend HTTP contract is authoritative.
    //
    // This transport validates the JSON envelope and integer
    // metadata, but does not implement full DTO schema validation.
    return payload as T
  }

  async function requestNoContent(
    path: string,
    options: RequestOptions,
  ): Promise<void> {
    await sendRequest(path, options)
  }

  // ==========================================================
  // 6. Research projects
  // ==========================================================

  return {
    listProjects(
      query: ResearchProjectListQuery = {},
      signal?: AbortSignal,
    ): Promise<ResearchProjectPageResponse> {
      return requestJson(
        withQuery(PROJECTS_PATH, {
          offset: query.offset,
          limit: query.limit,
        }),
        {
          method: 'GET',
          expectedStatus: 200,
          signal,
        },
      )
    },

    getProject(
      projectId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ResearchProjectResponse> {
      return requestJson(projectPath(projectId), {
        method: 'GET',
        expectedStatus: 200,
        signal,
      })
    },

    createProject(
      request: CreateResearchProjectRequest,
      signal?: AbortSignal,
    ): Promise<ResearchProjectResponse> {
      return requestJson(PROJECTS_PATH, {
        method: 'POST',
        expectedStatus: 201,
        body: request,
        signal,
      })
    },

    renameProject(
      projectId: ResearchGuid,
      request: RenameResearchProjectRequest,
      signal?: AbortSignal,
    ): Promise<ResearchProjectResponse> {
      assertSafeInteger(
        request.expectedVersion,
        'expectedVersion',
      )

      return requestJson(projectPath(projectId), {
        method: 'PATCH',
        expectedStatus: 200,
        body: request,
        signal,
      })
    },

    deleteProject(
      projectId: ResearchGuid,
      query: DeleteResearchProjectQuery,
      signal?: AbortSignal,
    ): Promise<void> {
      return requestNoContent(
        withQuery(projectPath(projectId), {
          expectedVersion: query.expectedVersion,
        }),
        {
          method: 'DELETE',
          expectedStatus: 204,
          signal,
        },
      )
    },

    // ========================================================
    // 7. Research blueprints
    // ========================================================

    listBlueprints(
      signal?: AbortSignal,
    ): Promise<ResearchBlueprintCatalogResponse> {
      return requestJson(BLUEPRINTS_PATH, {
        method: 'GET',
        expectedStatus: 200,
        signal,
      })
    },

    getBlueprint(
      blueprintId: ResearchBlueprintIdentifier,
      version?: string,
      signal?: AbortSignal,
    ): Promise<ResearchBlueprintResponse> {
      const path =
        `${BLUEPRINTS_PATH}/${encodePathSegment(blueprintId)}`

      return requestJson(
        withQuery(path, { version }),
        {
          method: 'GET',
          expectedStatus: 200,
          signal,
        },
      )
    },

    // ========================================================
    // 8. Workspace persistence
    // ========================================================

    getWorkspace(
      projectId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ResearchWorkspaceResponse> {
      return requestJson(workspacePath(projectId), {
        method: 'GET',
        expectedStatus: 200,
        signal,
      })
    },

    async downloadWorkspaceZip(projectId: ResearchGuid, signal?: AbortSignal): Promise<Blob> {
      const response = await send(workspacePath(projectId) + '/zip', {
        method: 'GET', headers: {Accept:'application/zip'}, signal,
      })
      if (!response.ok) throw await readHttpError(response, signal)
      if (response.headers.get('content-type')?.split(';')[0] !== 'application/zip')
        throw new ResearchApiError(0, 'INVALID_WORKSPACE_RESPONSE', 'Expected a ZIP download.')
      return response.blob()
    },

    async parseWorkspaceZip(projectId: ResearchGuid, file: Blob, signal?: AbortSignal): Promise<unknown> {
      if (file.size > 8 * 1024 * 1024)
        throw new ResearchApiError(0, 'INVALID_WORKSPACE_REQUEST', 'ZIP exceeds 8 MiB.')
      const token = await getCsrfToken(signal)
      const response = await send(workspacePath(projectId) + '/zip/parse', {
        method:'POST', headers:{'Content-Type':'application/zip',Accept:'application/json',[CSRF_HEADER]:token}, body:file, signal,
      })
      if (!response.ok) throw await readHttpError(response, signal)
      return readJsonResponse(response, signal)
    },

    saveWorkspace(
      projectId: ResearchGuid,
      request: SaveResearchWorkspaceRequest,
      signal?: AbortSignal,
    ): Promise<ResearchWorkspaceSaveResponse> {
      return requestJson(workspacePath(projectId), {
        method: 'PUT',
        expectedStatus: 200,
        body: request,
        signal,
      })
    },

    // ========================================================
    // 9. Immutable workspace revision history
    // ========================================================

    listRevisions(
      projectId: ResearchGuid,
      query: ResearchWorkspaceHistoryQuery = {},
      signal?: AbortSignal,
    ): Promise<ResearchWorkspaceHistoryResponse> {
      return requestJson(
        withQuery(revisionsPath(projectId), {
          beforeRevisionNumber:
            query.beforeRevisionNumber,
          limit: query.limit,
        }),
        {
          method: 'GET',
          expectedStatus: 200,
          signal,
        },
      )
    },

    getRevision(
      projectId: ResearchGuid,
      revisionId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<HistoricalResearchWorkspaceResponse> {
      const path =
        `${revisionsPath(projectId)}/${encodePathSegment(revisionId)}`

      return requestJson(path, {
        method: 'GET',
        expectedStatus: 200,
        signal,
      })
    },

    // ========================================================
    // 10. Persistent run configurations
    // ========================================================

    listRunConfigurations(
      projectId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ResearchRunConfigurationListResponse> {
      return requestJson(
        runConfigurationsPath(projectId),
        {
          method: 'GET',
          expectedStatus: 200,
          signal,
        },
      )
    },

    getRunConfiguration(
      projectId: ResearchGuid,
      configurationId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ResearchRunConfigurationViewResponse> {
      const path =
        `${runConfigurationsPath(projectId)}/${encodePathSegment(configurationId)}`

      return requestJson(path, {
        method: 'GET',
        expectedStatus: 200,
        signal,
      })
    },

    createRunConfiguration(
      projectId: ResearchGuid,
      request: CreateResearchRunConfigurationRequest,
      signal?: AbortSignal,
    ): Promise<ResearchRunConfigurationResponse> {
      return requestJson(
        runConfigurationsPath(projectId),
        {
          method: 'POST',
          expectedStatus: 201,
          body: request,
          signal,
        },
      )
    },

    updateRunConfiguration(
      projectId: ResearchGuid,
      configurationId: ResearchGuid,
      request: UpdateResearchRunConfigurationRequest,
      signal?: AbortSignal,
    ): Promise<ResearchRunConfigurationResponse> {
      assertSafeInteger(
        request.expectedVersion,
        'expectedVersion',
      )

      const path =
        `${runConfigurationsPath(projectId)}/${encodePathSegment(configurationId)}`

      return requestJson(path, {
        method: 'PUT',
        expectedStatus: 200,
        body: request,
        signal,
      })
    },

    deleteRunConfiguration(
      projectId: ResearchGuid,
      configurationId: ResearchGuid,
      query: DeleteResearchRunConfigurationQuery,
      signal?: AbortSignal,
    ): Promise<void> {
      const path =
        `${runConfigurationsPath(projectId)}/${encodePathSegment(configurationId)}`

      return requestNoContent(
        withQuery(path, {
          expectedVersion: query.expectedVersion,
        }),
        {
          method: 'DELETE',
          expectedStatus: 204,
          signal,
        },
      )
    },

    // ========================================================
    // 11. Dataset attachments
    // ========================================================

    listDatasetAttachments(
      projectId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ResearchDatasetAttachmentListResponse> {
      return requestJson(
        datasetAttachmentsPath(projectId),
        {
          method: 'GET',
          expectedStatus: 200,
          signal,
        },
      )
    },

    getDatasetAttachment(
      projectId: ResearchGuid,
      attachmentId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ResearchDatasetAttachmentResponse> {
      const path =
        `${datasetAttachmentsPath(projectId)}/${encodePathSegment(attachmentId)}`

      return requestJson(path, {
        method: 'GET',
        expectedStatus: 200,
        signal,
      })
    },

    createDatasetAttachment(
      projectId: ResearchGuid,
      request: CreateResearchDatasetAttachmentRequest,
      signal?: AbortSignal,
    ): Promise<ResearchDatasetAttachmentResponse> {
      return requestJson(
        datasetAttachmentsPath(projectId),
        {
          method: 'POST',
          expectedStatus: 201,
          body: request,
          signal,
        },
      )
    },

    deleteDatasetAttachment(
      projectId: ResearchGuid,
      attachmentId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<void> {
      const path =
        `${datasetAttachmentsPath(projectId)}/${encodePathSegment(attachmentId)}`

      return requestNoContent(path, {
        method: 'DELETE',
        expectedStatus: 204,
        signal,
      })
    },
  }
}

// ============================================================
// 12. Production client
// ============================================================

export type ResearchApiClient =
  ReturnType<typeof createResearchApiClient>

export const researchApi =
  createResearchApiClient()
import {
  researchApi,
  ResearchApiError,
} from './researchApi'

import type {
  ResearchApiClient,
} from './researchApi'

import type {
  CreateResearchProjectRequest,
  ResearchGuid,
  ResearchProjectResponse,
  ResearchProjectTemplateIdentifier,
} from './researchContracts'

// ============================================================
// 1. Catalog policies
// ============================================================

/**
 * Matches ResearchProjectPagination.MaximumLimit
 * in the backend application contracts.
 */
export const RESEARCH_PROJECT_PAGE_SIZE = 100

/**
 * Backend pagination offsets are signed Int32 values.
 */
const MAXIMUM_PAGINATION_OFFSET = 2_147_483_647

const PROJECT_TEMPLATES =
  new Set<ResearchProjectTemplateIdentifier>([
    'blank',
    'exploratory',
    'modular',
    'experiment',
    'pipeline',
    'momentum',
    'options',
  ])

const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

// ============================================================
// 2. Public catalog types
// ============================================================

/**
 * Restrict the catalog to the API operations it actually needs.
 */
export type ResearchProjectCatalogTransport = Pick<
  ResearchApiClient,
  | 'listProjects'
  | 'getProject'
  | 'createProject'
  | 'renameProject'
  | 'deleteProject'
>

/**
 * A project identity together with the version observed
 * by the user.
 *
 * Mutations must preserve this version rather than silently
 * fetching a newer version before modifying the project.
 */
export type ResearchProjectIdentity = Pick<
  ResearchProjectResponse,
  'id' | 'version'
>

// ============================================================
// 3. Validation helpers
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

function isGuid(value: unknown): value is string {
  return (
    typeof value === 'string'
    && GUID_PATTERN.test(value)
    && value !== EMPTY_GUID
  )
}

function isNonNegativeInteger(
  value: unknown,
): value is number {
  return (
    typeof value === 'number'
    && Number.isSafeInteger(value)
    && value >= 0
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

function isValidTimestamp(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && Number.isFinite(Date.parse(value))
  )
}

function invalidProject(
  message: string,
): ResearchApiError {
  return new ResearchApiError(
    0,
    'INVALID_PROJECT_RESPONSE',
    message,
  )
}

function invalidCatalogPage(
  message: string,
): ResearchApiError {
  return new ResearchApiError(
    0,
    'INVALID_PROJECT_CATALOG_PAGE',
    message,
  )
}

function validateProjectId(
  projectId: unknown,
): asserts projectId is ResearchGuid {
  if (!isGuid(projectId)) {
    throw new ResearchApiError(
      0,
      'INVALID_PROJECT_ID',
      'A valid research project identifier is required.',
    )
  }
}

function validateIdentity(
  identity: ResearchProjectIdentity,
): void {
  validateProjectId(identity.id)

  if (!isNonNegativeInteger(identity.version)) {
    throw new ResearchApiError(
      0,
      'INVALID_PROJECT_VERSION',
      'A valid project concurrency version is required.',
    )
  }
}

// ============================================================
// 4. Project metadata validation
// ============================================================

/**
 * Validate the metadata required by the project dashboard.
 *
 * The backend remains authoritative for domain validation.
 * This function protects frontend state from malformed
 * or incompatible HTTP responses.
 */
export function validateResearchProject(
  value: unknown,
): ResearchProjectResponse {
  if (!isRecord(value)) {
    throw invalidProject(
      'The server returned invalid research project metadata.',
    )
  }

  if (!isGuid(value.id)) {
    throw invalidProject(
      'The server returned an invalid project identifier.',
    )
  }

  if (!isNonEmptyString(value.name)) {
    throw invalidProject(
      'The server returned an invalid project name.',
    )
  }

  if (
    typeof value.template !== 'string'
    || !PROJECT_TEMPLATES.has(
      value.template as ResearchProjectTemplateIdentifier,
    )
  ) {
    throw invalidProject(
      'The server returned an unsupported project template.',
    )
  }

  if (!isNonNegativeInteger(value.version)) {
    throw invalidProject(
      'The server returned an invalid project version.',
    )
  }

  if (
    !isNonNegativeInteger(
      value.currentRevisionNumber,
    )
  ) {
    throw invalidProject(
      'The server returned an invalid workspace revision number.',
    )
  }

  // A project without revisions must have a null revision ID.
  if (
    value.currentRevisionNumber === 0
    && value.currentRevisionId !== null
  ) {
    throw invalidProject(
      'The project has inconsistent workspace revision metadata.',
    )
  }

  // A project with revisions must reference a valid revision.
  if (
    value.currentRevisionNumber > 0
    && !isGuid(value.currentRevisionId)
  ) {
    throw invalidProject(
      'The project has an invalid current revision identifier.',
    )
  }

  if (
    value.blueprintVersion !== null
    && !isNonEmptyString(value.blueprintVersion)
  ) {
    throw invalidProject(
      'The server returned an invalid blueprint version.',
    )
  }

  if (
    !isValidTimestamp(value.createdAtUtc)
    || !isValidTimestamp(value.updatedAtUtc)
  ) {
    throw invalidProject(
      'The server returned invalid project timestamps.',
    )
  }

  if (
    Date.parse(value.updatedAtUtc)
    < Date.parse(value.createdAtUtc)
  ) {
    throw invalidProject(
      'The project timestamps are inconsistent.',
    )
  }

  // Return only the validated public HTTP properties.
  return {
    id: value.id,
    name: value.name,

    template:
      value.template as ResearchProjectTemplateIdentifier,

    currentRevisionId:
      value.currentRevisionId as ResearchGuid | null,

    currentRevisionNumber:
      value.currentRevisionNumber,

    version: value.version,

    blueprintVersion:
      value.blueprintVersion as string | null,

    createdAtUtc: value.createdAtUtc,
    updatedAtUtc: value.updatedAtUtc,
  }
}

function assertMatchingProject(
  project: ResearchProjectResponse,
  expectedProjectId: ResearchGuid,
): void {
  if (
    project.id.toLowerCase()
    !== expectedProjectId.toLowerCase()
  ) {
    throw invalidProject(
      'The server returned a different research project.',
    )
  }
}

// ============================================================
// 5. Project catalog service
// ============================================================

export function createResearchProjectCatalog(
  api: ResearchProjectCatalogTransport = researchApi,
) {
  return {
    // --------------------------------------------------------
    // Load all accessible projects using backend pagination.
    // --------------------------------------------------------

    async listAll(
      signal?: AbortSignal,
    ): Promise<ResearchProjectResponse[]> {
      const projects: ResearchProjectResponse[] = []

      const seenIds = new Set<string>()

      let offset = 0

      while (true) {
        signal?.throwIfAborted()

        const page = await api.listProjects(
          {
            offset,
            limit: RESEARCH_PROJECT_PAGE_SIZE,
          },
          signal,
        )

        signal?.throwIfAborted()

        if (
          !isRecord(page)
          || !Array.isArray(page.items)
          || page.offset !== offset
          || page.limit !== RESEARCH_PROJECT_PAGE_SIZE
          || typeof page.hasMore !== 'boolean'
        ) {
          throw invalidCatalogPage(
            'The server returned invalid pagination metadata.',
          )
        }

        if (
          page.items.length
          > RESEARCH_PROJECT_PAGE_SIZE
        ) {
          throw invalidCatalogPage(
            'The project page exceeds its requested size.',
          )
        }

        // The backend returns a full page whenever
        // additional projects are available.
        if (
          page.hasMore
          && page.items.length
            !== RESEARCH_PROJECT_PAGE_SIZE
        ) {
          throw invalidCatalogPage(
            'The project catalog returned inconsistent pagination.',
          )
        }

        for (const item of page.items) {
          const project =
            validateResearchProject(item)

          const normalizedId =
            project.id.toLowerCase()

          // Offset pagination is not a consistent snapshot
          // when projects change between requests.
          //
          // Reject detected duplicates instead of presenting
          // an apparently complete but inconsistent catalog.
          if (seenIds.has(normalizedId)) {
            throw new ResearchApiError(
              0,
              'PROJECT_CATALOG_CHANGED',
              'The project catalog changed while loading. Refresh and try again.',
            )
          }

          seenIds.add(normalizedId)

          projects.push(project)
        }

        if (!page.hasMore) {
          return projects
        }

        const nextOffset =
          offset + page.items.length

        if (
          nextOffset <= offset
          || nextOffset > MAXIMUM_PAGINATION_OFFSET
        ) {
          throw invalidCatalogPage(
            'The project catalog pagination cannot advance safely.',
          )
        }

        offset = nextOffset
      }
    },

    // --------------------------------------------------------
    // Retrieve a specific server-backed project.
    // --------------------------------------------------------

    async get(
      projectId: ResearchGuid,
      signal?: AbortSignal,
    ): Promise<ResearchProjectResponse> {
      validateProjectId(projectId)

      signal?.throwIfAborted()

      const response =
        await api.getProject(
          projectId,
          signal,
        )

      const project =
        validateResearchProject(response)

      assertMatchingProject(
        project,
        projectId,
      )

      return project
    },

    // --------------------------------------------------------
    // Create a project using a backend blueprint.
    // --------------------------------------------------------

    async create(
      request: CreateResearchProjectRequest,
      signal?: AbortSignal,
    ): Promise<ResearchProjectResponse> {
      signal?.throwIfAborted()

      const response =
        await api.createProject(
          request,
          signal,
        )

      const project =
        validateResearchProject(response)

      if (project.template !== request.template) {
        throw invalidProject(
          'The created project does not match the requested blueprint.',
        )
      }

      if (
        request.blueprintVersion != null
        && project.blueprintVersion
          !== request.blueprintVersion
      ) {
        throw invalidProject(
          'The created project does not match the requested blueprint version.',
        )
      }

      // Blueprint-based creation must persist the initial
      // workspace revision in the same transaction.
      if (
        project.currentRevisionNumber !== 1
        || project.currentRevisionId === null
      ) {
        throw invalidProject(
          'The created project does not contain its initial workspace revision.',
        )
      }

      return project
    },

    // --------------------------------------------------------
    // Rename using the version already observed by the user.
    // --------------------------------------------------------

    async rename(
      identity: ResearchProjectIdentity,
      name: string,
      signal?: AbortSignal,
    ): Promise<ResearchProjectResponse> {
      validateIdentity(identity)

      signal?.throwIfAborted()

      const response =
        await api.renameProject(
          identity.id,
          {
            name,
            expectedVersion: identity.version,
          },
          signal,
        )

      const project =
        validateResearchProject(response)

      assertMatchingProject(
        project,
        identity.id,
      )

      // A no-op rename may preserve the current version.
      // A successful response must never move it backward.
      if (project.version < identity.version) {
        throw invalidProject(
          'The renamed project returned an outdated version.',
        )
      }

      return project
    },

    // --------------------------------------------------------
    // Soft-delete using the observed project version.
    // --------------------------------------------------------

    async remove(
      identity: ResearchProjectIdentity,
      signal?: AbortSignal,
    ): Promise<void> {
      validateIdentity(identity)

      signal?.throwIfAborted()

      await api.deleteProject(
        identity.id,
        {
          expectedVersion: identity.version,
        },
        signal,
      )
    },
  }
}

// ============================================================
// 6. Production catalog
// ============================================================

export type ResearchProjectCatalog =
  ReturnType<typeof createResearchProjectCatalog>

export const researchProjectCatalog =
  createResearchProjectCatalog()
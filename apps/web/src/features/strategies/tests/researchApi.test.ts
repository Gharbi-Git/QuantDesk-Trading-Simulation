import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createResearchApiClient,
  ResearchApiError,
} from '../api/researchApi'

import type {
  ResearchApiClient,
} from '../api/researchApi'

import type {
  CreateResearchProjectRequest,
  CreateResearchRunConfigurationRequest,
  UpdateResearchRunConfigurationRequest,
  SaveResearchWorkspaceRequest,
  CreateResearchDatasetAttachmentRequest,
} from '../api/researchContracts'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const CONFIGURATION_ID =
  '33333333-3333-4333-8333-333333333333'

const ATTACHMENT_ID =
  '44444444-4444-4444-8444-444444444444'

const PROJECTS_PATH =
  '/api/research/projects'

const PROJECT_PATH =
  `${PROJECTS_PATH}/${PROJECT_ID}`

const CONFIGURATIONS_PATH =
  `${PROJECT_PATH}/run-configurations`

const ATTACHMENTS_PATH =
  `${PROJECT_PATH}/dataset-attachments`

const CSRF_PATH =
  '/api/auth/csrf'

const CSRF_TOKEN =
  'test-csrf-token'

const projectResponse = {
  id: PROJECT_ID,
  name: 'Mean Reversion',
  template: 'modular',
  currentRevisionId: REVISION_ID,
  currentRevisionNumber: 1,
  version: 1,
  createdAtUtc: '2026-12-02T10:00:00Z',
  updatedAtUtc: '2026-12-02T10:00:00Z',
  blueprintVersion: '1.0',
}

const createProjectRequest:
  CreateResearchProjectRequest = {
    name: 'Mean Reversion',
    template: 'modular',
    blueprintVersion: '1.0',
  }

const saveWorkspaceRequest:
  SaveResearchWorkspaceRequest = {
    expectedRevisionId: REVISION_ID,
    workspace: {
      nodes: [
        {
          id: 'main-file',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: 'print("Hello QuantDesk")',
        },
      ],
    },
  }

const createConfigurationRequest:
  CreateResearchRunConfigurationRequest = {
    name: 'Research execution',
    entryPointFileId: 'main-file',
    expectedRevisionId: REVISION_ID,
    mode: 'script',
    environmentProfileId: 'python-basic',
    resourceProfileId: 'standard',
    parameters: {
      lookback: 252,
      random_seed: 42,
    },
  }

const updateConfigurationRequest:
  UpdateResearchRunConfigurationRequest = {
    ...createConfigurationRequest,
    name: 'Updated execution',
    expectedVersion: 2,
  }

const createAttachmentRequest:
  CreateResearchDatasetAttachmentRequest = {
    datasetId: 'us-equities',
    datasetVersion: 'v2026_11',
    alias: 'equities',
    format: 'csv',
  }

// ============================================================
// 2. Mock transport helpers
// ============================================================

function jsonResponse(
  payload: unknown,
  status = 200,
): Response {
  return new Response(
    JSON.stringify(payload),
    {
      status,
      headers: {
        'Content-Type': 'application/json',
      },
    },
  )
}

function emptyResponse(
  status = 204,
): Response {
  return new Response(null, { status })
}

function csrfResponse(): Response {
  return jsonResponse({
    csrfToken: CSRF_TOKEN,
  })
}

function createMockClient() {
  const fetchMock = vi.fn<typeof fetch>()

  const api =
    createResearchApiClient(fetchMock)

  return {
    api,
    fetchMock,
  }
}

// ============================================================
// 3. GET endpoint routing
// ============================================================

interface ReadEndpointCase {
  name: string
  path: string
  invoke: (
    api: ResearchApiClient,
    signal?: AbortSignal,
  ) => Promise<unknown>
}

const readEndpoints: ReadEndpointCase[] = [
  {
    name: 'list projects',
    path: `${PROJECTS_PATH}?offset=10&limit=20`,
    invoke: (api, signal) =>
      api.listProjects(
        {
          offset: 10,
          limit: 20,
        },
        signal,
      ),
  },
  {
    name: 'get project',
    path: PROJECT_PATH,
    invoke: (api, signal) =>
      api.getProject(PROJECT_ID, signal),
  },
  {
    name: 'list blueprints',
    path: '/api/research/blueprints',
    invoke: (api, signal) =>
      api.listBlueprints(signal),
  },
  {
    name: 'get blueprint',
    path: '/api/research/blueprints/modular?version=1.0',
    invoke: (api, signal) =>
      api.getBlueprint(
        'modular',
        '1.0',
        signal,
      ),
  },
  {
    name: 'get workspace',
    path: `${PROJECT_PATH}/workspace`,
    invoke: (api, signal) =>
      api.getWorkspace(PROJECT_ID, signal),
  },
  {
    name: 'list revisions',
    path:
      `${PROJECT_PATH}/revisions`
      + '?beforeRevisionNumber=12&limit=5',
    invoke: (api, signal) =>
      api.listRevisions(
        PROJECT_ID,
        {
          beforeRevisionNumber: 12,
          limit: 5,
        },
        signal,
      ),
  },
  {
    name: 'get historical revision',
    path:
      `${PROJECT_PATH}/revisions/${REVISION_ID}`,
    invoke: (api, signal) =>
      api.getRevision(
        PROJECT_ID,
        REVISION_ID,
        signal,
      ),
  },
  {
    name: 'list run configurations',
    path: CONFIGURATIONS_PATH,
    invoke: (api, signal) =>
      api.listRunConfigurations(
        PROJECT_ID,
        signal,
      ),
  },
  {
    name: 'get run configuration',
    path:
      `${CONFIGURATIONS_PATH}/${CONFIGURATION_ID}`,
    invoke: (api, signal) =>
      api.getRunConfiguration(
        PROJECT_ID,
        CONFIGURATION_ID,
        signal,
      ),
  },
  {
    name: 'list dataset attachments',
    path: ATTACHMENTS_PATH,
    invoke: (api, signal) =>
      api.listDatasetAttachments(
        PROJECT_ID,
        signal,
      ),
  },
  {
    name: 'get dataset attachment',
    path:
      `${ATTACHMENTS_PATH}/${ATTACHMENT_ID}`,
    invoke: (api, signal) =>
      api.getDatasetAttachment(
        PROJECT_ID,
        ATTACHMENT_ID,
        signal,
      ),
  },
]

describe('Research API read endpoints', () => {
  it.each(readEndpoints)(
    '$name uses the correct authenticated GET request',
    async ({ path, invoke }) => {
      const { api, fetchMock } =
        createMockClient()

      const controller =
        new AbortController()

      const payload = {
        items: [],
      }

      fetchMock.mockResolvedValueOnce(
        jsonResponse(payload),
      )

      const result = await invoke(
        api,
        controller.signal,
      )

      expect(result).toEqual(payload)

      expect(fetchMock).toHaveBeenCalledTimes(1)

      const [url, init] =
        fetchMock.mock.calls[0]

      expect(url).toBe(path)

      expect(init).toMatchObject({
        method: 'GET',
        credentials: 'same-origin',
        cache: 'no-store',
        redirect: 'error',
        signal: controller.signal,
      })

      const headers = new Headers(init?.headers)

      expect(headers.get('Accept'))
        .toBe('application/json')

      expect(headers.has('X-CSRF-TOKEN'))
        .toBe(false)

      expect(headers.has('Content-Type'))
        .toBe(false)

      expect(init?.body).toBeUndefined()
    },
  )

  it('omits unspecified project pagination', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ items: [] }),
    )

    await api.listProjects()

    expect(fetchMock.mock.calls[0][0])
      .toBe(PROJECTS_PATH)
  })

  it('preserves an explicit zero offset', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ items: [] }),
    )

    await api.listProjects({
      offset: 0,
    })

    expect(fetchMock.mock.calls[0][0])
      .toBe(`${PROJECTS_PATH}?offset=0`)
  })

  it('omits unspecified revision pagination', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse({ items: [] }),
    )

    await api.listRevisions(PROJECT_ID)

    expect(fetchMock.mock.calls[0][0])
      .toBe(`${PROJECT_PATH}/revisions`)
  })

  it('loads the active blueprint without a version', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse({
        identifier: 'modular',
        version: '1.0',
      }),
    )

    await api.getBlueprint('modular')

    expect(fetchMock.mock.calls[0][0])
      .toBe('/api/research/blueprints/modular')
  })
})

// ============================================================
// 4. Mutation endpoint routing
// ============================================================

interface MutationEndpointCase {
  name: string
  path: string
  method: 'POST' | 'PUT' | 'PATCH' | 'DELETE'
  status: number
  body?: unknown
  invoke: (
    api: ResearchApiClient,
    signal?: AbortSignal,
  ) => Promise<unknown>
}

const mutationEndpoints: MutationEndpointCase[] = [
  {
    name: 'create project',
    path: PROJECTS_PATH,
    method: 'POST',
    status: 201,
    body: createProjectRequest,
    invoke: (api, signal) =>
      api.createProject(
        createProjectRequest,
        signal,
      ),
  },
  {
    name: 'rename project',
    path: PROJECT_PATH,
    method: 'PATCH',
    status: 200,
    body: {
      name: 'Updated project',
      expectedVersion: 1,
    },
    invoke: (api, signal) =>
      api.renameProject(
        PROJECT_ID,
        {
          name: 'Updated project',
          expectedVersion: 1,
        },
        signal,
      ),
  },
  {
    name: 'delete project',
    path: `${PROJECT_PATH}?expectedVersion=1`,
    method: 'DELETE',
    status: 204,
    invoke: (api, signal) =>
      api.deleteProject(
        PROJECT_ID,
        {
          expectedVersion: 1,
        },
        signal,
      ),
  },
  {
    name: 'save workspace',
    path: `${PROJECT_PATH}/workspace`,
    method: 'PUT',
    status: 200,
    body: saveWorkspaceRequest,
    invoke: (api, signal) =>
      api.saveWorkspace(
        PROJECT_ID,
        saveWorkspaceRequest,
        signal,
      ),
  },
  {
    name: 'create run configuration',
    path: CONFIGURATIONS_PATH,
    method: 'POST',
    status: 201,
    body: createConfigurationRequest,
    invoke: (api, signal) =>
      api.createRunConfiguration(
        PROJECT_ID,
        createConfigurationRequest,
        signal,
      ),
  },
  {
    name: 'update run configuration',
    path:
      `${CONFIGURATIONS_PATH}/${CONFIGURATION_ID}`,
    method: 'PUT',
    status: 200,
    body: updateConfigurationRequest,
    invoke: (api, signal) =>
      api.updateRunConfiguration(
        PROJECT_ID,
        CONFIGURATION_ID,
        updateConfigurationRequest,
        signal,
      ),
  },
  {
    name: 'delete run configuration',
    path:
      `${CONFIGURATIONS_PATH}/${CONFIGURATION_ID}`
      + '?expectedVersion=2',
    method: 'DELETE',
    status: 204,
    invoke: (api, signal) =>
      api.deleteRunConfiguration(
        PROJECT_ID,
        CONFIGURATION_ID,
        {
          expectedVersion: 2,
        },
        signal,
      ),
  },
  {
    name: 'create dataset attachment',
    path: ATTACHMENTS_PATH,
    method: 'POST',
    status: 201,
    body: createAttachmentRequest,
    invoke: (api, signal) =>
      api.createDatasetAttachment(
        PROJECT_ID,
        createAttachmentRequest,
        signal,
      ),
  },
  {
    name: 'delete dataset attachment',
    path:
      `${ATTACHMENTS_PATH}/${ATTACHMENT_ID}`,
    method: 'DELETE',
    status: 204,
    invoke: (api, signal) =>
      api.deleteDatasetAttachment(
        PROJECT_ID,
        ATTACHMENT_ID,
        signal,
      ),
  },
]

describe('Research API mutation endpoints', () => {
  it.each(mutationEndpoints)(
    '$name obtains CSRF protection and sends the correct request',
    async ({
      path,
      method,
      status,
      body,
      invoke,
    }) => {
      const { api, fetchMock } =
        createMockClient()

      const controller =
        new AbortController()

      const payload = {
        id: PROJECT_ID,
        version: 1,
      }

      fetchMock
        .mockResolvedValueOnce(csrfResponse())
        .mockResolvedValueOnce(
          status === 204
            ? emptyResponse()
            : jsonResponse(payload, status),
        )

      const result = await invoke(
        api,
        controller.signal,
      )

      expect(result).toEqual(
        status === 204
          ? undefined
          : payload,
      )

      expect(fetchMock).toHaveBeenCalledTimes(2)

      const [csrfUrl, csrfInit] =
        fetchMock.mock.calls[0]

      expect(csrfUrl).toBe(CSRF_PATH)

      expect(csrfInit).toMatchObject({
        method: 'GET',
        credentials: 'same-origin',
        cache: 'no-store',
        redirect: 'error',
        signal: controller.signal,
      })

      const [requestUrl, requestInit] =
        fetchMock.mock.calls[1]

      expect(requestUrl).toBe(path)

      expect(requestInit).toMatchObject({
        method,
        credentials: 'same-origin',
        cache: 'no-store',
        redirect: 'error',
        signal: controller.signal,
      })

      const headers =
        new Headers(requestInit?.headers)

      expect(headers.get('X-CSRF-TOKEN'))
        .toBe(CSRF_TOKEN)

      expect(headers.get('Accept'))
        .toBe('application/json')

      if (body === undefined) {
        expect(requestInit?.body)
          .toBeUndefined()

        expect(headers.has('Content-Type'))
          .toBe(false)
      } else {
        expect(headers.get('Content-Type'))
          .toBe('application/json')

        expect(
          JSON.parse(String(requestInit?.body)),
        ).toEqual(body)
      }
    },
  )

  it('obtains a fresh token for each mutation', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock
      .mockResolvedValueOnce(
        jsonResponse({
          csrfToken: 'first-token',
        }),
      )
      .mockResolvedValueOnce(
        jsonResponse(projectResponse, 201),
      )
      .mockResolvedValueOnce(
        jsonResponse({
          csrfToken: 'second-token',
        }),
      )
      .mockResolvedValueOnce(
        jsonResponse(projectResponse),
      )

    await api.createProject(
      createProjectRequest,
    )

    await api.renameProject(
      PROJECT_ID,
      {
        name: 'Renamed',
        expectedVersion: 1,
      },
    )

    expect(fetchMock).toHaveBeenCalledTimes(4)

    expect(
      new Headers(
        fetchMock.mock.calls[1][1]?.headers,
      ).get('X-CSRF-TOKEN'),
    ).toBe('first-token')

    expect(
      new Headers(
        fetchMock.mock.calls[3][1]?.headers,
      ).get('X-CSRF-TOKEN'),
    ).toBe('second-token')
  })
})

// ============================================================
// 5. CSRF failure handling
// ============================================================

describe('Research API CSRF protection', () => {
  it.each([
    {},
    { csrfToken: null },
    { csrfToken: '' },
    { csrfToken: '   ' },
    { csrfToken: 123 },
    { csrfToken: 'token-one,token-two' },
    { csrfToken: 'token\r\ninvalid' },
  ])(
    'rejects invalid token payload %#',
    async (payload) => {
      const { api, fetchMock } =
        createMockClient()

      fetchMock.mockResolvedValueOnce(
        jsonResponse(payload),
      )

      await expect(
        api.createProject(
          createProjectRequest,
        ),
      ).rejects.toMatchObject({
        code: 'INVALID_CSRF_TOKEN',
      })

      expect(fetchMock)
        .toHaveBeenCalledTimes(1)
    },
  )

  it('does not submit a mutation after CSRF HTTP failure', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      emptyResponse(401),
    )

    await expect(
      api.createProject(
        createProjectRequest,
      ),
    ).rejects.toMatchObject({
      status: 401,
      code: 'UNAUTHORIZED',
      isUnauthorized: true,
    })

    expect(fetchMock)
      .toHaveBeenCalledTimes(1)
  })

  it('rejects unexpected CSRF success status', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      emptyResponse(204),
    )

    await expect(
      api.createProject(
        createProjectRequest,
      ),
    ).rejects.toMatchObject({
      code: 'UNEXPECTED_HTTP_STATUS',
    })

    expect(fetchMock)
      .toHaveBeenCalledTimes(1)
  })
})

// ============================================================
// 6. Structured API errors
// ============================================================

describe('Research API error handling', () => {
  it('preserves backend concurrency errors', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock
      .mockResolvedValueOnce(csrfResponse())
      .mockResolvedValueOnce(
        jsonResponse(
          {
            code: 'WORKSPACE_REVISION_CONFLICT',
            error: 'The workspace has changed.',
          },
          409,
        ),
      )

    await expect(
      api.saveWorkspace(
        PROJECT_ID,
        saveWorkspaceRequest,
      ),
    ).rejects.toMatchObject({
      name: 'ResearchApiError',
      status: 409,
      code: 'WORKSPACE_REVISION_CONFLICT',
      message: 'The workspace has changed.',
      isConflict: true,
    })

    // There must be no automatic retry.
    expect(fetchMock)
      .toHaveBeenCalledTimes(2)
  })

  it.each([
    [400, 'BAD_REQUEST'],
    [401, 'UNAUTHORIZED'],
    [403, 'FORBIDDEN'],
    [404, 'NOT_FOUND'],
    [409, 'CONFLICT'],
    [413, 'PAYLOAD_TOO_LARGE'],
    [415, 'UNSUPPORTED_MEDIA_TYPE'],
    [422, 'UNPROCESSABLE_ENTITY'],
    [500, 'HTTP_500'],
    [503, 'HTTP_503'],
  ])(
    'handles empty HTTP %i error responses',
    async (status, code) => {
      const { api, fetchMock } =
        createMockClient()

      fetchMock.mockResolvedValueOnce(
        emptyResponse(status),
      )

      await expect(
        api.listProjects(),
      ).rejects.toMatchObject({
        status,
        code,
      })
    },
  )

  it('preserves an error message without a backend code', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse(
        {
          error: 'Request rejected.',
        },
        400,
      ),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      status: 400,
      code: 'BAD_REQUEST',
      message: 'Request rejected.',
    })
  })

  it('handles an HTML reverse-proxy error safely', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      new Response(
        '<html>Service unavailable</html>',
        {
          status: 503,
          headers: {
            'Content-Type': 'text/html',
          },
        },
      ),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      status: 503,
      code: 'HTTP_503',
    })
  })

  it('handles malformed JSON error responses', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      new Response(
        '{invalid-json',
        {
          status: 500,
          headers: {
            'Content-Type': 'application/json',
          },
        },
      ),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      status: 500,
      code: 'HTTP_500',
    })
  })

  it('classifies failed network requests', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockRejectedValueOnce(
      new TypeError('Failed to fetch'),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      status: 0,
      code: 'NETWORK_ERROR',
      isNetworkError: true,
    })
  })

  it('does not retry a failed mutation transport', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock
      .mockResolvedValueOnce(csrfResponse())
      .mockRejectedValueOnce(
        new TypeError('Connection interrupted'),
      )

    await expect(
      api.createProject(
        createProjectRequest,
      ),
    ).rejects.toMatchObject({
      code: 'NETWORK_ERROR',
    })

    expect(fetchMock)
      .toHaveBeenCalledTimes(2)
  })

  it('exposes useful error classification properties', () => {
    expect(
      new ResearchApiError(
        403,
        'FORBIDDEN',
        'Forbidden',
      ).isForbidden,
    ).toBe(true)

    expect(
      new ResearchApiError(
        404,
        'NOT_FOUND',
        'Not found',
      ).isNotFound,
    ).toBe(true)

    expect(
      new ResearchApiError(
        413,
        'PAYLOAD_TOO_LARGE',
        'Too large',
      ).isPayloadTooLarge,
    ).toBe(true)

    expect(
      new ResearchApiError(
        409,
        'CONFLICT',
        'Conflict',
      ).isUnauthorized,
    ).toBe(false)
  })
})

// ============================================================
// 7. Successful response validation
// ============================================================

describe('Research API response validation', () => {
  it('returns typed project metadata', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse(projectResponse),
    )

    const project =
      await api.getProject(PROJECT_ID)

    expect(project.id).toBe(PROJECT_ID)

    expect(project.name)
      .toBe('Mean Reversion')

    expect(project.version).toBe(1)

    expect(project.currentRevisionId)
      .toBe(REVISION_ID)
  })

  it('rejects HTML returned with HTTP 200', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      new Response(
        '<html>Login page</html>',
        {
          status: 200,
          headers: {
            'Content-Type': 'text/html',
          },
        },
      ),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_CONTENT_TYPE',
    })
  })

  it('rejects malformed successful JSON', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      new Response(
        '{broken',
        {
          status: 200,
          headers: {
            'Content-Type': 'application/json',
          },
        },
      ),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      code: 'INVALID_JSON_RESPONSE',
    })
  })

  it.each([
    null,
    [],
    'unexpected',
    123,
    true,
  ])(
    'rejects a non-object response %#',
    async (payload) => {
      const { api, fetchMock } =
        createMockClient()

      fetchMock.mockResolvedValueOnce(
        jsonResponse(payload),
      )

      await expect(
        api.listProjects(),
      ).rejects.toMatchObject({
        code: 'INVALID_RESPONSE_BODY',
      })
    },
  )

  it('rejects unexpected successful HTTP statuses', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse(
        { items: [] },
        201,
      ),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      status: 201,
      code: 'UNEXPECTED_HTTP_STATUS',
    })
  })

  it('rejects unsafe project versions', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse({
        ...projectResponse,
        version: Number.MAX_SAFE_INTEGER + 1,
      }),
    )

    await expect(
      api.getProject(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_METADATA',
    })
  })

  it('rejects unsafe nested revision numbers', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse({
        project: projectResponse,
        revision: {
          revisionNumber:
            Number.MAX_SAFE_INTEGER + 1,
        },
        workspace: {
          nodes: [],
        },
      }),
    )

    await expect(
      api.getWorkspace(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_METADATA',
    })
  })

  it('rejects unsafe metadata inside paginated items', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse({
        items: [
          {
            ...projectResponse,
            version: -1,
          },
        ],
        offset: 0,
        limit: 20,
        hasMore: false,
      }),
    )

    await expect(
      api.listProjects(),
    ).rejects.toMatchObject({
      code: 'INVALID_RESPONSE_METADATA',
    })
  })

  it('accepts string blueprint versions', async () => {
    const { api, fetchMock } =
      createMockClient()

    const blueprint = {
      identifier: 'modular',
      version: '1.0',
      displayName: 'Modular Research',
    }

    fetchMock.mockResolvedValueOnce(
      jsonResponse({
        items: [blueprint],
      }),
    )

    const result =
      await api.listBlueprints()

    expect(result.items[0].version)
      .toBe('1.0')
  })

  it('does not interpret arbitrary parameters as concurrency metadata', async () => {
    const { api, fetchMock } =
      createMockClient()

    const payload = {
      configuration: {
        version: 1,
        parameters: {
          version: 'model-v2',
          limit: 12.5,
          offset: -0.25,
        },
      },
    }

    fetchMock.mockResolvedValueOnce(
      jsonResponse(payload),
    )

    await expect(
      api.getRunConfiguration(
        PROJECT_ID,
        CONFIGURATION_ID,
      ),
    ).resolves.toEqual(payload)
  })
})

// ============================================================
// 8. Client argument validation
// ============================================================

describe('Research API client arguments', () => {
  it.each([
    -1,
    1.5,
    Infinity,
    NaN,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects invalid concurrency version %s',
    (expectedVersion) => {
      const { api, fetchMock } =
        createMockClient()

      expect(() =>
        api.renameProject(
          PROJECT_ID,
          {
            name: 'Updated project',
            expectedVersion,
          },
        ),
      ).toThrow(ResearchApiError)

      expect(fetchMock)
        .not.toHaveBeenCalled()
    },
  )

  it('rejects an unsafe deletion version', () => {
    const { api, fetchMock } =
      createMockClient()

    expect(() =>
      api.deleteProject(
        PROJECT_ID,
        {
          expectedVersion:
            Number.MAX_SAFE_INTEGER + 1,
        },
      ),
    ).toThrow(ResearchApiError)

    expect(fetchMock)
      .not.toHaveBeenCalled()
  })

  it('rejects invalid pagination numbers', () => {
    const { api, fetchMock } =
      createMockClient()

    expect(() =>
      api.listProjects({
        offset: -1,
      }),
    ).toThrow(ResearchApiError)

    expect(fetchMock)
      .not.toHaveBeenCalled()
  })

  it.each([
    '',
    '   ',
    '.',
    '..',
  ])(
    'rejects invalid resource identifier %#',
    (projectId) => {
      const { api, fetchMock } =
        createMockClient()

      expect(() =>
        api.getProject(projectId),
      ).toThrow(ResearchApiError)

      expect(fetchMock)
        .not.toHaveBeenCalled()
    },
  )

  it('encodes resource identifiers as path segments', async () => {
    const { api, fetchMock } =
      createMockClient()

    fetchMock.mockResolvedValueOnce(
      jsonResponse(projectResponse),
    )

    await api.getProject('project/name?test=1')

    expect(fetchMock.mock.calls[0][0])
      .toBe(
        `${PROJECTS_PATH}/project%2Fname%3Ftest%3D1`,
      )
  })
})

// ============================================================
// 9. Request cancellation
// ============================================================

describe('Research API request cancellation', () => {
  it('preserves a fetch AbortError', async () => {
    const { api, fetchMock } =
      createMockClient()

    const controller =
      new AbortController()

    const abortError = new DOMException(
      'Request aborted',
      'AbortError',
    )

    fetchMock.mockRejectedValueOnce(
      abortError,
    )

    await expect(
      api.listProjects(
        {},
        controller.signal,
      ),
    ).rejects.toBe(abortError)
  })

  it('does not start an already cancelled request', async () => {
    const { api, fetchMock } =
      createMockClient()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      api.listProjects(
        {},
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(fetchMock)
      .not.toHaveBeenCalled()
  })

  it('does not submit a mutation cancelled during CSRF acquisition', async () => {
    const { api, fetchMock } =
      createMockClient()

    const controller =
      new AbortController()

    fetchMock.mockImplementationOnce(
      async () => {
        controller.abort()

        return csrfResponse()
      },
    )

    await expect(
      api.createProject(
        createProjectRequest,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(fetchMock)
      .toHaveBeenCalledTimes(1)
  })
})
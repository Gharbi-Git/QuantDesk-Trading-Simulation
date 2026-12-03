import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createResearchProjectCatalog,
  RESEARCH_PROJECT_PAGE_SIZE,
  validateResearchProject,
} from '../api/researchProjectCatalog'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ResearchProjectCatalogTransport,
} from '../api/researchProjectCatalog'

import type {
  CreateResearchProjectRequest,
  ResearchProjectPageResponse,
  ResearchProjectResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

const CREATED_AT =
  '2026-12-02T10:00:00Z'

const UPDATED_AT =
  '2026-12-02T11:00:00Z'

function project(
  overrides: Partial<ResearchProjectResponse> = {},
): ResearchProjectResponse {
  return {
    id: PROJECT_ID,
    name: 'Quantitative Research',
    template: 'modular',
    blueprintVersion: '1.0',
    currentRevisionId: REVISION_ID,
    currentRevisionNumber: 1,
    version: 5,
    createdAtUtc: CREATED_AT,
    updatedAtUtc: UPDATED_AT,
    ...overrides,
  }
}

function indexedProject(
  index: number,
): ResearchProjectResponse {
  return project({
    id:
      '11111111-1111-4111-8111-'
      + index.toString(16).padStart(12, '0'),

    name: `Research Project ${index}`,
  })
}

function page(
  items: ResearchProjectResponse[],
  offset = 0,
  hasMore = false,
): ResearchProjectPageResponse {
  return {
    items,
    offset,
    limit: RESEARCH_PROJECT_PAGE_SIZE,
    hasMore,
  }
}

function fullPage(
  start = 0,
): ResearchProjectResponse[] {
  return Array.from(
    {
      length: RESEARCH_PROJECT_PAGE_SIZE,
    },
    (_, index) =>
      indexedProject(start + index),
  )
}

function setup() {
  const api = {
    listProjects:
      vi.fn<
        ResearchProjectCatalogTransport['listProjects']
      >(),

    getProject:
      vi.fn<
        ResearchProjectCatalogTransport['getProject']
      >(),

    createProject:
      vi.fn<
        ResearchProjectCatalogTransport['createProject']
      >(),

    renameProject:
      vi.fn<
        ResearchProjectCatalogTransport['renameProject']
      >(),

    deleteProject:
      vi.fn<
        ResearchProjectCatalogTransport['deleteProject']
      >(),
  }

  const catalog =
    createResearchProjectCatalog(api)

  return {
    api,
    catalog,
  }
}

const createRequest: CreateResearchProjectRequest = {
  name: 'Quantitative Research',
  template: 'modular',
  blueprintVersion: '1.0',
}

// ============================================================
// 2. Project metadata validation
// ============================================================

describe('Research project metadata validation', () => {
  it('accepts valid server project metadata', () => {
    const input = project()

    expect(
      validateResearchProject(input),
    ).toEqual(input)
  })

  it.each([
    'blank',
    'exploratory',
    'modular',
    'experiment',
    'pipeline',
    'momentum',
    'options',
  ] as const)(
    'accepts persisted template %s',
    (template) => {
      expect(
        validateResearchProject(
          project({ template }),
        ).template,
      ).toBe(template)
    },
  )

  it('accepts legacy projects without revisions', () => {
    const input = project({
      template: 'momentum',
      blueprintVersion: null,
      currentRevisionId: null,
      currentRevisionNumber: 0,
      version: 0,
    })

    expect(
      validateResearchProject(input),
    ).toEqual(input)
  })

  it('does not expose unknown response properties', () => {
    const input = {
      ...project(),
      internalOwnerId: 'unexpected-owner',
      internalDatabaseState: {},
    }

    const result =
      validateResearchProject(input)

    expect(result).toEqual(project())

    expect(result)
      .not.toHaveProperty('internalOwnerId')

    expect(result)
      .not.toHaveProperty('internalDatabaseState')
  })

  it.each([
    null,
    undefined,
    [],
    'project',
    42,
    {},
  ])(
    'rejects malformed project metadata %#',
    (input) => {
      expect(() =>
        validateResearchProject(input),
      ).toThrow(ResearchApiError)
    },
  )

  it.each([
    '',
    'local-project',
    '00000000-0000-0000-0000-000000000000',
  ])(
    'rejects invalid project ID %s',
    (id) => {
      expect(() =>
        validateResearchProject(
          project({ id }),
        ),
      ).toThrow(ResearchApiError)
    },
  )

  it.each([
    '',
    '   ',
  ])(
    'rejects empty project names %#',
    (name) => {
      expect(() =>
        validateResearchProject(
          project({ name }),
        ),
      ).toThrow(ResearchApiError)
    },
  )

  it('rejects unsupported project templates', () => {
    expect(() =>
      validateResearchProject({
        ...project(),
        template: 'unknown-template',
      }),
    ).toThrow(ResearchApiError)
  })

  it.each([
    -1,
    1.5,
    NaN,
    Infinity,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects invalid concurrency version %s',
    (version) => {
      expect(() =>
        validateResearchProject(
          project({ version }),
        ),
      ).toThrow(ResearchApiError)
    },
  )

  it.each([
    -1,
    0.5,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects invalid revision number %s',
    (currentRevisionNumber) => {
      expect(() =>
        validateResearchProject(
          project({
            currentRevisionNumber,
          }),
        ),
      ).toThrow(ResearchApiError)
    },
  )

  it('rejects a revision ID without a revision number', () => {
    expect(() =>
      validateResearchProject(
        project({
          currentRevisionNumber: 0,
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a revision number without a revision ID', () => {
    expect(() =>
      validateResearchProject(
        project({
          currentRevisionId: null,
          currentRevisionNumber: 1,
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an invalid current revision ID', () => {
    expect(() =>
      validateResearchProject(
        project({
          currentRevisionId: 'invalid-revision',
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an empty blueprint version', () => {
    expect(() =>
      validateResearchProject(
        project({
          blueprintVersion: '',
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an invalid creation timestamp', () => {
    expect(() =>
      validateResearchProject(
        project({
          createdAtUtc: 'invalid-date',
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an invalid update timestamp', () => {
    expect(() =>
      validateResearchProject(
        project({
          updatedAtUtc: 'invalid-date',
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects inconsistent timestamps', () => {
    expect(() =>
      validateResearchProject(
        project({
          updatedAtUtc:
            '2026-12-01T10:00:00Z',
        }),
      ),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 3. Catalog loading and pagination
// ============================================================

describe('Research project catalog loading', () => {
  it('returns an empty server catalog', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page([]),
    )

    await expect(
      catalog.listAll(),
    ).resolves.toEqual([])

    expect(api.listProjects)
      .toHaveBeenCalledTimes(1)

    expect(api.listProjects)
      .toHaveBeenCalledWith(
        {
          offset: 0,
          limit: 100,
        },
        undefined,
      )
  })

  it('loads a single project page', async () => {
    const { api, catalog } = setup()

    const projects = [
      indexedProject(1),
      indexedProject(2),
    ]

    api.listProjects.mockResolvedValueOnce(
      page(projects),
    )

    await expect(
      catalog.listAll(),
    ).resolves.toEqual(projects)
  })

  it('loads multiple pages without truncating the catalog', async () => {
    const { api, catalog } = setup()

    const first = fullPage(0)

    const second = fullPage(100)

    const third = [
      indexedProject(200),
      indexedProject(201),
    ]

    api.listProjects
      .mockResolvedValueOnce(
        page(first, 0, true),
      )
      .mockResolvedValueOnce(
        page(second, 100, true),
      )
      .mockResolvedValueOnce(
        page(third, 200, false),
      )

    const result =
      await catalog.listAll()

    expect(result).toHaveLength(202)

    expect(result).toEqual([
      ...first,
      ...second,
      ...third,
    ])

    expect(api.listProjects)
      .toHaveBeenCalledTimes(3)

    expect(api.listProjects)
      .toHaveBeenNthCalledWith(
        1,
        {
          offset: 0,
          limit: 100,
        },
        undefined,
      )

    expect(api.listProjects)
      .toHaveBeenNthCalledWith(
        2,
        {
          offset: 100,
          limit: 100,
        },
        undefined,
      )

    expect(api.listProjects)
      .toHaveBeenNthCalledWith(
        3,
        {
          offset: 200,
          limit: 100,
        },
        undefined,
      )
  })

  it('does not request another page when hasMore is false', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page(fullPage(), 0, false),
    )

    await expect(
      catalog.listAll(),
    ).resolves.toHaveLength(100)

    expect(api.listProjects)
      .toHaveBeenCalledTimes(1)
  })

  it('rejects duplicate project identifiers within a page', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page([
        project(),
        project(),
      ]),
    )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'PROJECT_CATALOG_CHANGED',
    })
  })

  it('detects duplicate project identifiers across pages', async () => {
    const { api, catalog } = setup()

    api.listProjects
      .mockResolvedValueOnce(
        page(fullPage(), 0, true),
      )
      .mockResolvedValueOnce(
        page([
          indexedProject(99),
        ], 100, false),
      )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'PROJECT_CATALOG_CHANGED',
    })
  })

  it('detects case-insensitive GUID duplicates', async () => {
    const { api, catalog } = setup()

    const id =
      'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'

    api.listProjects.mockResolvedValueOnce(
      page([
        project({ id }),
        project({
          id: id.toUpperCase(),
        }),
      ]),
    )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'PROJECT_CATALOG_CHANGED',
    })
  })

  it('rejects an incorrect pagination offset', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page([], 10),
    )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_CATALOG_PAGE',
    })
  })

  it('rejects an incorrect pagination limit', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce({
      ...page([]),
      limit: 50,
    })

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_CATALOG_PAGE',
    })
  })

  it('rejects an oversized project page', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page([
        ...fullPage(),
        indexedProject(100),
      ]),
    )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_CATALOG_PAGE',
    })
  })

  it('rejects an empty page that claims more results exist', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page([], 0, true),
    )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_CATALOG_PAGE',
    })

    expect(api.listProjects)
      .toHaveBeenCalledTimes(1)
  })

  it('rejects an incomplete page that claims more results exist', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page([project()], 0, true),
    )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_CATALOG_PAGE',
    })
  })

  it('rejects malformed projects within a catalog page', async () => {
    const { api, catalog } = setup()

    api.listProjects.mockResolvedValueOnce(
      page([
        project({
          id: 'invalid-id',
        }),
      ]),
    )

    await expect(
      catalog.listAll(),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_RESPONSE',
    })
  })

  it('preserves backend authentication errors', async () => {
    const { api, catalog } = setup()

    const error = new ResearchApiError(
      401,
      'UNAUTHORIZED',
      'Authentication required.',
    )

    api.listProjects.mockRejectedValueOnce(error)

    await expect(
      catalog.listAll(),
    ).rejects.toBe(error)
  })

  it('does not return a partial catalog when a later page fails', async () => {
    const { api, catalog } = setup()

    const error = new ResearchApiError(
      503,
      'HTTP_503',
      'Service unavailable.',
    )

    api.listProjects
      .mockResolvedValueOnce(
        page(fullPage(), 0, true),
      )
      .mockRejectedValueOnce(error)

    await expect(
      catalog.listAll(),
    ).rejects.toBe(error)

    expect(api.listProjects)
      .toHaveBeenCalledTimes(2)
  })
})

// ============================================================
// 4. Project retrieval
// ============================================================

describe('Research project retrieval', () => {
  it('retrieves a project using its server identifier', async () => {
    const { api, catalog } = setup()

    api.getProject.mockResolvedValueOnce(
      project(),
    )

    await expect(
      catalog.get(PROJECT_ID),
    ).resolves.toEqual(project())

    expect(api.getProject)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        undefined,
      )
  })

  it('rejects a local identifier before making a request', async () => {
    const { api, catalog } = setup()

    await expect(
      catalog.get('momentum'),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_ID',
    })

    expect(api.getProject)
      .not.toHaveBeenCalled()
  })

  it('rejects a mismatched project response', async () => {
    const { api, catalog } = setup()

    api.getProject.mockResolvedValueOnce(
      project({
        id: OTHER_PROJECT_ID,
      }),
    )

    await expect(
      catalog.get(PROJECT_ID),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_RESPONSE',
    })
  })

  it('preserves project-not-found errors', async () => {
    const { api, catalog } = setup()

    const error = new ResearchApiError(
      404,
      'PROJECT_NOT_FOUND',
      'Project not found.',
    )

    api.getProject.mockRejectedValueOnce(error)

    await expect(
      catalog.get(PROJECT_ID),
    ).rejects.toBe(error)
  })
})

// ============================================================
// 5. Project creation
// ============================================================

describe('Research project creation', () => {
  it('creates a project through its backend blueprint', async () => {
    const { api, catalog } = setup()

    api.createProject.mockResolvedValueOnce(
      project(),
    )

    await expect(
      catalog.create(createRequest),
    ).resolves.toEqual(project())

    expect(api.createProject)
      .toHaveBeenCalledWith(
        createRequest,
        undefined,
      )

    expect(api.createProject)
      .toHaveBeenCalledTimes(1)
  })

  it('rejects a mismatched returned blueprint', async () => {
    const { api, catalog } = setup()

    api.createProject.mockResolvedValueOnce(
      project({
        template: 'pipeline',
      }),
    )

    await expect(
      catalog.create(createRequest),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_RESPONSE',
    })
  })

  it('rejects a mismatched returned blueprint version', async () => {
    const { api, catalog } = setup()

    api.createProject.mockResolvedValueOnce(
      project({
        blueprintVersion: '2.0',
      }),
    )

    await expect(
      catalog.create(createRequest),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_RESPONSE',
    })
  })

  it('accepts the active version selected by the backend', async () => {
    const { api, catalog } = setup()

    api.createProject.mockResolvedValueOnce(
      project(),
    )

    await expect(
      catalog.create({
        name: 'Quantitative Research',
        template: 'modular',
      }),
    ).resolves.toEqual(project())
  })

  it('requires the initial persisted workspace revision', async () => {
    const { api, catalog } = setup()

    api.createProject.mockResolvedValueOnce(
      project({
        currentRevisionId: null,
        currentRevisionNumber: 0,
      }),
    )

    await expect(
      catalog.create(createRequest),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_RESPONSE',
    })
  })

  it('preserves backend uniqueness conflicts', async () => {
    const { api, catalog } = setup()

    const error = new ResearchApiError(
      409,
      'PROJECT_NAME_CONFLICT',
      'A project with this name already exists.',
    )

    api.createProject.mockRejectedValueOnce(error)

    await expect(
      catalog.create(createRequest),
    ).rejects.toBe(error)

    expect(api.createProject)
      .toHaveBeenCalledTimes(1)
  })
})

// ============================================================
// 6. Project renaming and concurrency
// ============================================================

describe('Research project renaming', () => {
  it('uses the exact observed project version', async () => {
    const { api, catalog } = setup()

    const original = project({
      version: 5,
    })

    const renamed = project({
      name: 'Updated Research',
      version: 6,
    })

    api.renameProject.mockResolvedValueOnce(
      renamed,
    )

    await expect(
      catalog.rename(
        original,
        'Updated Research',
      ),
    ).resolves.toEqual(renamed)

    expect(api.renameProject)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        {
          name: 'Updated Research',
          expectedVersion: 5,
        },
        undefined,
      )

    expect(api.getProject)
      .not.toHaveBeenCalled()

    expect(original.version).toBe(5)
  })

  it('accepts an unchanged version for a no-op rename', async () => {
    const { api, catalog } = setup()

    const original = project()

    api.renameProject.mockResolvedValueOnce(
      original,
    )

    await expect(
      catalog.rename(
        original,
        original.name,
      ),
    ).resolves.toEqual(original)
  })

  it('rejects an outdated returned version', async () => {
    const { api, catalog } = setup()

    api.renameProject.mockResolvedValueOnce(
      project({
        version: 4,
      }),
    )

    await expect(
      catalog.rename(
        project({ version: 5 }),
        'Updated Research',
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_RESPONSE',
    })
  })

  it('rejects a different returned project', async () => {
    const { api, catalog } = setup()

    api.renameProject.mockResolvedValueOnce(
      project({
        id: OTHER_PROJECT_ID,
      }),
    )

    await expect(
      catalog.rename(
        project(),
        'Updated Research',
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_RESPONSE',
    })
  })

  it('preserves concurrency conflicts without retrying', async () => {
    const { api, catalog } = setup()

    const error = new ResearchApiError(
      409,
      'PROJECT_VERSION_CONFLICT',
      'The project has changed.',
    )

    api.renameProject.mockRejectedValueOnce(error)

    await expect(
      catalog.rename(
        project(),
        'Updated Research',
      ),
    ).rejects.toBe(error)

    expect(api.renameProject)
      .toHaveBeenCalledTimes(1)

    expect(api.getProject)
      .not.toHaveBeenCalled()
  })

  it('rejects invalid concurrency versions before sending a request', async () => {
    const { api, catalog } = setup()

    await expect(
      catalog.rename(
        project({
          version: Number.MAX_SAFE_INTEGER + 1,
        }),
        'Updated Research',
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_VERSION',
    })

    expect(api.renameProject)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 7. Project deletion
// ============================================================

describe('Research project deletion', () => {
  it('deletes using the observed project version', async () => {
    const { api, catalog } = setup()

    api.deleteProject.mockResolvedValueOnce(
      undefined,
    )

    await expect(
      catalog.remove(
        project({ version: 7 }),
      ),
    ).resolves.toBeUndefined()

    expect(api.deleteProject)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        {
          expectedVersion: 7,
        },
        undefined,
      )

    expect(api.getProject)
      .not.toHaveBeenCalled()
  })

  it('supports a valid zero concurrency version', async () => {
    const { api, catalog } = setup()

    api.deleteProject.mockResolvedValueOnce(
      undefined,
    )

    await catalog.remove(
      project({ version: 0 }),
    )

    expect(api.deleteProject)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        {
          expectedVersion: 0,
        },
        undefined,
      )
  })

  it('rejects local projects', async () => {
    const { api, catalog } = setup()

    await expect(
      catalog.remove({
        id: 'momentum',
        version: 0,
      }),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_ID',
    })

    expect(api.deleteProject)
      .not.toHaveBeenCalled()
  })

  it('rejects negative concurrency versions', async () => {
    const { api, catalog } = setup()

    await expect(
      catalog.remove(
        project({ version: -1 }),
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_PROJECT_VERSION',
    })

    expect(api.deleteProject)
      .not.toHaveBeenCalled()
  })

  it('does not retry a conflicting deletion', async () => {
    const { api, catalog } = setup()

    const error = new ResearchApiError(
      409,
      'PROJECT_VERSION_CONFLICT',
      'The project has changed.',
    )

    api.deleteProject.mockRejectedValueOnce(error)

    await expect(
      catalog.remove(project()),
    ).rejects.toBe(error)

    expect(api.deleteProject)
      .toHaveBeenCalledTimes(1)

    expect(api.getProject)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 8. Cancellation
// ============================================================

describe('Research project catalog cancellation', () => {
  it('does not load an already cancelled catalog', async () => {
    const { api, catalog } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      catalog.listAll(controller.signal),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.listProjects)
      .not.toHaveBeenCalled()
  })

  it('propagates the signal across pagination requests', async () => {
    const { api, catalog } = setup()

    const controller =
      new AbortController()

    api.listProjects
      .mockResolvedValueOnce(
        page(fullPage(), 0, true),
      )
      .mockResolvedValueOnce(
        page([
          indexedProject(100),
        ], 100),
      )

    await catalog.listAll(
      controller.signal,
    )

    expect(api.listProjects)
      .toHaveBeenNthCalledWith(
        1,
        {
          offset: 0,
          limit: 100,
        },
        controller.signal,
      )

    expect(api.listProjects)
      .toHaveBeenNthCalledWith(
        2,
        {
          offset: 100,
          limit: 100,
        },
        controller.signal,
      )
  })

  it('stops pagination when cancellation occurs between pages', async () => {
    const { api, catalog } = setup()

    const controller =
      new AbortController()

    api.listProjects.mockImplementationOnce(
      async () => {
        controller.abort()

        return page(
          fullPage(),
          0,
          true,
        )
      },
    )

    await expect(
      catalog.listAll(controller.signal),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.listProjects)
      .toHaveBeenCalledTimes(1)
  })

  it('does not create a project after cancellation', async () => {
    const { api, catalog } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      catalog.create(
        createRequest,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.createProject)
      .not.toHaveBeenCalled()
  })

  it('forwards cancellation signals to project operations', async () => {
    const { api, catalog } = setup()

    const controller =
      new AbortController()

    const original = project()

    api.getProject.mockResolvedValueOnce(
      original,
    )

    api.createProject.mockResolvedValueOnce(
      original,
    )

    api.renameProject.mockResolvedValueOnce(
      project({
        name: 'Renamed',
        version: 6,
      }),
    )

    api.deleteProject.mockResolvedValueOnce(
      undefined,
    )

    await catalog.get(
      PROJECT_ID,
      controller.signal,
    )

    await catalog.create(
      createRequest,
      controller.signal,
    )

    await catalog.rename(
      original,
      'Renamed',
      controller.signal,
    )

    await catalog.remove(
      original,
      controller.signal,
    )

    expect(api.getProject)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        controller.signal,
      )

    expect(api.createProject)
      .toHaveBeenCalledWith(
        createRequest,
        controller.signal,
      )

    expect(api.renameProject)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        {
          name: 'Renamed',
          expectedVersion: 5,
        },
        controller.signal,
      )

    expect(api.deleteProject)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        {
          expectedVersion: 5,
        },
        controller.signal,
      )
  })
})
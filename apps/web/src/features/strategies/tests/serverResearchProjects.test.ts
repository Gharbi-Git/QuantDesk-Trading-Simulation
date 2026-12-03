import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createServerResearchProjects,
} from '../hooks/useServerResearchProjects'

import type {
  ServerResearchProjectCatalog,
} from '../hooks/useServerResearchProjects'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ResearchProjectResponse,
  CreateResearchProjectRequest,
} from '../api/researchContracts'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const SECOND_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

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

    createdAtUtc: '2026-12-02T10:00:00Z',
    updatedAtUtc: '2026-12-02T10:00:00Z',

    ...overrides,
  }
}

const createRequest: CreateResearchProjectRequest = {
  name: 'Quantitative Research',
  template: 'modular',
}

function deferred<T>() {
  let resolve!: (value: T) => void

  let reject!: (reason: unknown) => void

  const promise = new Promise<T>(
    (resolvePromise, rejectPromise) => {
      resolve = resolvePromise
      reject = rejectPromise
    },
  )

  return {
    promise,
    resolve,
    reject,
  }
}

function setup() {
  const catalog = {
    listAll:
      vi.fn<
        ServerResearchProjectCatalog['listAll']
      >(),

    create:
      vi.fn<
        ServerResearchProjectCatalog['create']
      >(),

    rename:
      vi.fn<
        ServerResearchProjectCatalog['rename']
      >(),

    remove:
      vi.fn<
        ServerResearchProjectCatalog['remove']
      >(),
  }

  const controller =
    createServerResearchProjects(catalog)

  return {
    catalog,
    controller,
  }
}

// ============================================================
// 2. Initial state and loading
// ============================================================

describe('Server research project loading', () => {
  it('starts with an empty catalog requiring a refresh', () => {
    const { controller } = setup()

    expect(
      controller.getSnapshot(),
    ).toEqual({
      projects: [],
      status: 'idle',
      error: null,
      requiresRefresh: true,
    })
  })

  it('loads the authoritative server catalog', async () => {
    const { catalog, controller } = setup()

    catalog.listAll.mockResolvedValueOnce([
      project(),
    ])

    await expect(
      controller.refresh(),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot(),
    ).toEqual({
      projects: [project()],
      status: 'ready',
      error: null,
      requiresRefresh: false,
    })
  })

  it('publishes a loading state while a request is pending', async () => {
    const { catalog, controller } = setup()

    const request =
      deferred<ResearchProjectResponse[]>()

    catalog.listAll.mockReturnValueOnce(
      request.promise,
    )

    const pending = controller.refresh()

    expect(
      controller.getSnapshot().status,
    ).toBe('loading')

    request.resolve([project()])

    await pending

    expect(
      controller.getSnapshot().status,
    ).toBe('ready')
  })

  it('sorts projects by most recent update', async () => {
    const { catalog, controller } = setup()

    const older = project()

    const newer = project({
      id: SECOND_PROJECT_ID,
      updatedAtUtc: '2026-12-02T12:00:00Z',
    })

    catalog.listAll.mockResolvedValueOnce([
      older,
      newer,
    ])

    await controller.refresh()

    expect(
      controller.getSnapshot().projects,
    ).toEqual([
      newer,
      older,
    ])
  })

  it('does not start simultaneous refresh requests', async () => {
    const { catalog, controller } = setup()

    const request =
      deferred<ResearchProjectResponse[]>()

    catalog.listAll.mockReturnValueOnce(
      request.promise,
    )

    const first = controller.refresh()

    await expect(
      controller.refresh(),
    ).resolves.toBe(false)

    expect(catalog.listAll)
      .toHaveBeenCalledTimes(1)

    request.resolve([])

    await first
  })

  it('preserves the previous catalog when refresh fails', async () => {
    const { catalog, controller } = setup()

    const original = project()

    catalog.listAll
      .mockResolvedValueOnce([original])
      .mockRejectedValueOnce(
        new ResearchApiError(
          503,
          'HTTP_503',
          'Service unavailable.',
        ),
      )

    await controller.refresh()

    await expect(
      controller.refresh(),
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      projects: [original],
      status: 'error',
      requiresRefresh: true,

      error: {
        status: 503,
        code: 'HTTP_503',
      },
    })
  })

  it('replaces stale data after a successful refresh', async () => {
    const { catalog, controller } = setup()

    const updated = project({
      version: 6,
      name: 'Updated Research',
    })

    catalog.listAll
      .mockResolvedValueOnce([project()])
      .mockResolvedValueOnce([updated])

    await controller.refresh()
    await controller.refresh()

    expect(
      controller.getSnapshot().projects,
    ).toEqual([updated])
  })
})

// ============================================================
// 3. Project creation
// ============================================================

describe('Server research project creation', () => {
  it('requires an initial catalog refresh before creation', async () => {
    const { catalog, controller } = setup()

    await expect(
      controller.create(createRequest),
    ).resolves.toBe(false)

    expect(catalog.create)
      .not.toHaveBeenCalled()
  })

  it('adds the project returned by the backend', async () => {
    const { catalog, controller } = setup()

    const created = project()

    catalog.listAll.mockResolvedValueOnce([])

    catalog.create.mockResolvedValueOnce(
      created,
    )

    await controller.refresh()

    await expect(
      controller.create(createRequest),
    ).resolves.toBe(true)

    expect(catalog.create)
      .toHaveBeenCalledWith(createRequest)

    expect(
      controller.getSnapshot().projects,
    ).toEqual([created])
  })

  it('preserves existing projects after creating another project', async () => {
    const { catalog, controller } = setup()

    const original = project()

    const created = project({
      id: SECOND_PROJECT_ID,
      name: 'Second Research Project',
      updatedAtUtc: '2026-12-02T12:00:00Z',
    })

    catalog.listAll.mockResolvedValueOnce([
      original,
    ])

    catalog.create.mockResolvedValueOnce(
      created,
    )

    await controller.refresh()

    await controller.create({
      name: created.name,
      template: 'modular',
    })

    expect(
      controller.getSnapshot().projects,
    ).toEqual([
      created,
      original,
    ])
  })

  it('does not publish an optimistic project before confirmation', async () => {
    const { catalog, controller } = setup()

    const pending =
      deferred<ResearchProjectResponse>()

    catalog.listAll.mockResolvedValueOnce([])

    catalog.create.mockReturnValueOnce(
      pending.promise,
    )

    await controller.refresh()

    const creation =
      controller.create(createRequest)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      projects: [],
      status: 'mutating',
    })

    pending.resolve(project())

    await creation

    expect(
      controller.getSnapshot().projects,
    ).toEqual([project()])
  })

  it('allows correction after a rejected duplicate name', async () => {
    const { catalog, controller } = setup()

    catalog.listAll.mockResolvedValueOnce([
      project(),
    ])

    catalog.create.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'PROJECT_NAME_CONFLICT',
        'The project name already exists.',
      ),
    )

    await controller.refresh()

    await expect(
      controller.create(createRequest),
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      projects: [project()],
      status: 'ready',
      requiresRefresh: false,

      error: {
        code: 'PROJECT_NAME_CONFLICT',
      },
    })

    const corrected = project({
      id: SECOND_PROJECT_ID,
      name: 'Unique Research Name',
    })

    catalog.create.mockResolvedValueOnce(
      corrected,
    )

    await expect(
      controller.create({
        name: corrected.name,
        template: 'modular',
      }),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot().error,
    ).toBeNull()

    expect(
      controller.getSnapshot().projects,
    ).toHaveLength(2)
  })
})

// ============================================================
// 4. Rename operations and concurrency
// ============================================================

describe('Server research project renaming', () => {
  it('preserves the observed concurrency version', async () => {
    const { catalog, controller } = setup()

    const original = project()

    const renamed = project({
      name: 'Updated Name',
      version: 6,
    })

    catalog.listAll.mockResolvedValueOnce([
      original,
    ])

    catalog.rename.mockResolvedValueOnce(
      renamed,
    )

    await controller.refresh()

    const identity = {
      id: original.id,
      version: original.version,
    }

    await expect(
      controller.rename(
        identity,
        renamed.name,
      ),
    ).resolves.toBe(true)

    expect(catalog.rename)
      .toHaveBeenCalledWith(
        identity,
        renamed.name,
      )

    expect(
      controller.getSnapshot().projects,
    ).toEqual([renamed])
  })

  it('does not replace an observed version with a newer version', async () => {
    const { catalog, controller } = setup()

    catalog.listAll.mockResolvedValueOnce([
      project({
        version: 6,
      }),
    ])

    catalog.rename.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'PROJECT_VERSION_CONFLICT',
        'The project has changed.',
      ),
    )

    await controller.refresh()

    const observedIdentity = {
      id: PROJECT_ID,
      version: 5,
    }

    await controller.rename(
      observedIdentity,
      'New Name',
    )

    expect(catalog.rename)
      .toHaveBeenCalledWith(
        observedIdentity,
        'New Name',
      )

    expect(catalog.rename)
      .toHaveBeenCalledTimes(1)
  })

  it('requires reconciliation after a version conflict', async () => {
    const { catalog, controller } = setup()

    const original = project()

    catalog.listAll.mockResolvedValueOnce([
      original,
    ])

    catalog.rename.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'PROJECT_VERSION_CONFLICT',
        'The project has changed.',
      ),
    )

    await controller.refresh()

    await expect(
      controller.rename(
        original,
        'New Name',
      ),
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      projects: [original],
      status: 'error',
      requiresRefresh: true,

      error: {
        code: 'PROJECT_VERSION_CONFLICT',
      },
    })

    await expect(
      controller.rename(
        original,
        'Another Name',
      ),
    ).resolves.toBe(false)

    expect(catalog.rename)
      .toHaveBeenCalledTimes(1)
  })

  it('allows mutations again after successful reconciliation', async () => {
    const { catalog, controller } = setup()

    const original = project()

    const newer = project({
      version: 6,
    })

    const renamed = project({
      name: 'Reconciled Name',
      version: 7,
    })

    catalog.listAll
      .mockResolvedValueOnce([original])
      .mockResolvedValueOnce([newer])

    catalog.rename
      .mockRejectedValueOnce(
        new ResearchApiError(
          409,
          'PROJECT_VERSION_CONFLICT',
          'The project has changed.',
        ),
      )
      .mockResolvedValueOnce(renamed)

    await controller.refresh()

    await controller.rename(
      original,
      'Old Attempt',
    )

    await controller.refresh()

    expect(
      controller.getSnapshot().requiresRefresh,
    ).toBe(false)

    await expect(
      controller.rename(
        newer,
        renamed.name,
      ),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot().projects,
    ).toEqual([renamed])
  })
})

// ============================================================
// 5. Project deletion
// ============================================================

describe('Server research project deletion', () => {
  it('removes a project only after successful backend deletion', async () => {
    const { catalog, controller } = setup()

    const original = project()

    catalog.listAll.mockResolvedValueOnce([
      original,
    ])

    catalog.remove.mockResolvedValueOnce(
      undefined,
    )

    await controller.refresh()

    const identity = {
      id: original.id,
      version: original.version,
    }

    await expect(
      controller.remove(identity),
    ).resolves.toBe(true)

    expect(catalog.remove)
      .toHaveBeenCalledWith(identity)

    expect(
      controller.getSnapshot().projects,
    ).toEqual([])
  })

  it('does not remove unrelated projects', async () => {
    const { catalog, controller } = setup()

    const original = project()

    const other = project({
      id: SECOND_PROJECT_ID,
      name: 'Other Project',
    })

    catalog.listAll.mockResolvedValueOnce([
      original,
      other,
    ])

    catalog.remove.mockResolvedValueOnce(
      undefined,
    )

    await controller.refresh()

    await controller.remove(original)

    expect(
      controller.getSnapshot().projects,
    ).toEqual([other])
  })

  it('retains the project after failed deletion', async () => {
    const { catalog, controller } = setup()

    const original = project()

    catalog.listAll.mockResolvedValueOnce([
      original,
    ])

    catalog.remove.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'PROJECT_VERSION_CONFLICT',
        'The project has changed.',
      ),
    )

    await controller.refresh()

    await expect(
      controller.remove(original),
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      projects: [original],
      requiresRefresh: true,
    })
  })
})

// ============================================================
// 6. Simultaneous operation protection
// ============================================================

describe('Server project operation serialization', () => {
  it('prevents mutations while the catalog is loading', async () => {
    const { catalog, controller } = setup()

    const request =
      deferred<ResearchProjectResponse[]>()

    catalog.listAll.mockReturnValueOnce(
      request.promise,
    )

    const loading = controller.refresh()

    await expect(
      controller.create(createRequest),
    ).resolves.toBe(false)

    await expect(
      controller.rename(
        project(),
        'New Name',
      ),
    ).resolves.toBe(false)

    await expect(
      controller.remove(project()),
    ).resolves.toBe(false)

    expect(catalog.create)
      .not.toHaveBeenCalled()

    expect(catalog.rename)
      .not.toHaveBeenCalled()

    expect(catalog.remove)
      .not.toHaveBeenCalled()

    request.resolve([])

    await loading
  })

  it('blocks another mutation while a creation is pending', async () => {
    const { catalog, controller } = setup()

    const pending =
      deferred<ResearchProjectResponse>()

    catalog.listAll.mockResolvedValueOnce([])

    catalog.create.mockReturnValueOnce(
      pending.promise,
    )

    await controller.refresh()

    const first =
      controller.create(createRequest)

    await expect(
      controller.create(createRequest),
    ).resolves.toBe(false)

    await expect(
      controller.rename(
        project(),
        'Other Name',
      ),
    ).resolves.toBe(false)

    await expect(
      controller.remove(project()),
    ).resolves.toBe(false)

    expect(catalog.create)
      .toHaveBeenCalledTimes(1)

    expect(catalog.rename)
      .not.toHaveBeenCalled()

    expect(catalog.remove)
      .not.toHaveBeenCalled()

    pending.resolve(project())

    await first
  })

  it('does not refresh while a mutation is pending', async () => {
    const { catalog, controller } = setup()

    const pending =
      deferred<ResearchProjectResponse>()

    catalog.listAll.mockResolvedValueOnce([])

    catalog.create.mockReturnValueOnce(
      pending.promise,
    )

    await controller.refresh()

    const creation =
      controller.create(createRequest)

    await expect(
      controller.refresh(),
    ).resolves.toBe(false)

    expect(catalog.listAll)
      .toHaveBeenCalledTimes(1)

    pending.resolve(project())

    await creation
  })
})

// ============================================================
// 7. Ambiguous mutation outcomes
// ============================================================

describe('Server project mutation reconciliation', () => {
  it('does not retry an uncertain network failure', async () => {
    const { catalog, controller } = setup()

    catalog.listAll.mockResolvedValueOnce([])

    catalog.create.mockRejectedValueOnce(
      new ResearchApiError(
        0,
        'NETWORK_ERROR',
        'Connection interrupted.',
      ),
    )

    await controller.refresh()

    await expect(
      controller.create(createRequest),
    ).resolves.toBe(false)

    expect(catalog.create)
      .toHaveBeenCalledTimes(1)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      projects: [],
      status: 'error',
      requiresRefresh: true,

      error: {
        code: 'NETWORK_ERROR',
      },
    })
  })

  it('discovers a committed creation through reconciliation', async () => {
    const { catalog, controller } = setup()

    const committed = project()

    catalog.listAll
      .mockResolvedValueOnce([])
      .mockResolvedValueOnce([committed])

    catalog.create.mockRejectedValueOnce(
      new ResearchApiError(
        0,
        'NETWORK_ERROR',
        'Connection interrupted.',
      ),
    )

    await controller.refresh()

    await controller.create(createRequest)

    await controller.refresh()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      projects: [committed],
      status: 'ready',
      requiresRefresh: false,
      error: null,
    })

    expect(catalog.create)
      .toHaveBeenCalledTimes(1)
  })

  it('preserves authentication failure information', async () => {
    const { catalog, controller } = setup()

    catalog.listAll.mockRejectedValueOnce(
      new ResearchApiError(
        401,
        'UNAUTHORIZED',
        'Authentication required.',
      ),
    )

    await controller.refresh()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'error',
      requiresRefresh: true,

      error: {
        status: 401,
        code: 'UNAUTHORIZED',
      },
    })
  })

  it('does not dismiss a required reconciliation error', async () => {
    const { catalog, controller } = setup()

    catalog.listAll.mockRejectedValueOnce(
      new ResearchApiError(
        503,
        'HTTP_503',
        'Service unavailable.',
      ),
    )

    await controller.refresh()

    controller.clearError()

    expect(
      controller.getSnapshot().error?.code,
    ).toBe('HTTP_503')
  })

  it('allows correction of explicitly rejected input', async () => {
    const { catalog, controller } = setup()

    catalog.listAll.mockResolvedValueOnce([])

    catalog.create.mockRejectedValueOnce(
      new ResearchApiError(
        400,
        'INVALID_INPUT',
        'Invalid project name.',
      ),
    )

    await controller.refresh()

    await controller.create(createRequest)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'ready',
      requiresRefresh: false,
      error: {
        code: 'INVALID_INPUT',
      },
    })

    controller.clearError()

    expect(
      controller.getSnapshot().error,
    ).toBeNull()
  })
})

// ============================================================
// 8. Cancellation and stale responses
// ============================================================

describe('Server catalog request cancellation', () => {
  it('aborts an active catalog request', async () => {
    const { catalog, controller } = setup()

    const pending =
      deferred<ResearchProjectResponse[]>()

    catalog.listAll.mockReturnValueOnce(
      pending.promise,
    )

    const loading = controller.refresh()

    const signal =
      catalog.listAll.mock.calls[0][0]

    expect(signal?.aborted).toBe(false)

    controller.cancelRefresh()

    expect(signal?.aborted).toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'idle',
      requiresRefresh: true,
    })

    pending.resolve([project()])

    await expect(
      loading,
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot().projects,
    ).toEqual([])
  })

  it('ignores an old response after a newer refresh succeeds', async () => {
    const { catalog, controller } = setup()

    const oldRequest =
      deferred<ResearchProjectResponse[]>()

    const newerProject = project({
      version: 8,
      name: 'Latest Project',
    })

    catalog.listAll
      .mockReturnValueOnce(oldRequest.promise)
      .mockResolvedValueOnce([newerProject])

    const oldLoad = controller.refresh()

    controller.cancelRefresh()

    await controller.refresh()

    oldRequest.resolve([
      project({
        version: 5,
        name: 'Outdated Project',
      }),
    ])

    await oldLoad

    expect(
      controller.getSnapshot().projects,
    ).toEqual([newerProject])
  })

  it('ignores a cancelled request rejection', async () => {
    const { catalog, controller } = setup()

    const pending =
      deferred<ResearchProjectResponse[]>()

    catalog.listAll.mockReturnValueOnce(
      pending.promise,
    )

    const loading = controller.refresh()

    controller.cancelRefresh()

    pending.reject(
      new DOMException(
        'Aborted',
        'AbortError',
      ),
    )

    await expect(
      loading,
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot().error,
    ).toBeNull()
  })
})

// ============================================================
// 9. Observable React state contract
// ============================================================

describe('Server catalog subscriptions', () => {
  it('notifies subscribers about catalog transitions', async () => {
    const { catalog, controller } = setup()

    const listener = vi.fn()

    const unsubscribe =
      controller.subscribe(listener)

    catalog.listAll.mockResolvedValueOnce([
      project(),
    ])

    await controller.refresh()

    expect(listener)
      .toHaveBeenCalledTimes(2)

    unsubscribe()

    catalog.listAll.mockResolvedValueOnce([])

    await controller.refresh()

    expect(listener)
      .toHaveBeenCalledTimes(2)
  })

  it('preserves snapshot identity between state changes', () => {
    const { controller } = setup()

    expect(
      controller.getSnapshot(),
    ).toBe(
      controller.getSnapshot(),
    )
  })
})
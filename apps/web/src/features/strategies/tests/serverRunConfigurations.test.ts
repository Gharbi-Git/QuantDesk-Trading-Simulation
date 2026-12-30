import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createServerRunConfigurations,
  canMutateServerRunConfigurations,
  canCreateServerRunConfiguration,
} from '../hooks/useServerRunConfigurations'

import type {
  RunConfigurationCatalogReader,
} from '../hooks/useServerRunConfigurations'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import {
  normalizeServerRunConfigurationDraft,
} from '../api/researchRunConfigurationMutations'

import type {
  ResearchRunConfigurationMutations,
  CreateServerRunConfigurationRequest,
} from '../api/researchRunConfigurationMutations'

import type {
  ServerRunConfiguration,
  ServerRunConfigurationList,
  ServerRunConfigurationView,
} from '../api/researchRunConfigurationCatalog'

import type {
  WorkspaceNode,
} from '../types/workspace'

import {
  ResearchApiError,
} from '../api/researchApi'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const CONFIGURATION_ID =
  '22222222-2222-4222-8222-222222222222'

const NEW_CONFIGURATION_ID =
  '33333333-3333-4333-8333-333333333333'

const REVISION_ID =
  '44444444-4444-4444-8444-444444444444'

const NEXT_REVISION_ID =
  '55555555-5555-4555-8555-555555555555'

const TIMESTAMP =
  '2026-12-03T12:00:00Z'

function nodes(): WorkspaceNode[] {
  return [
    {
      id: 'signals',

      parentId: null,

      name: 'signals.py',

      kind: 'file',

      content: 'lookback = 252',
    },

    {
      id: 'risk',

      parentId: null,

      name: 'risk.py',

      kind: 'file',

      content: 'max_risk = 0.01',
    },

    {
      id: 'readme',

      parentId: null,

      name: 'README.md',

      kind: 'file',

      content: '# Research',
    },
  ]
}

function workspaceState(
  revisionId = REVISION_ID,

  revisionNumber = 5,

  source = nodes(),
): ServerWorkspaceState {
  return {
    projectId: PROJECT_ID,

    status: 'ready',

    baseline: {
      project: {
        id: PROJECT_ID,

        name: 'Volatility research',

        template: 'blank',

        blueprintVersion: '1.0',

        currentRevisionId: revisionId,

        currentRevisionNumber:
          revisionNumber,

        version: revisionNumber,

        createdAtUtc: TIMESTAMP,

        updatedAtUtc: TIMESTAMP,
      },

      revision: {
        id: revisionId,

        projectId: PROJECT_ID,

        revisionNumber,

        formatVersion: '1.0',

        archiveDigest:
          `sha256:${'a'.repeat(64)}`,

        compressedSizeBytes: 1024,

        uncompressedSizeBytes: 4096,

        entryCount: source.length + 1,

        createdAtUtc: TIMESTAMP,
      },

      nodes: structuredClone(source),
    },

    nodes: structuredClone(source),

    dirty: false,

    error: null,

    requiresReload: false,
  }
}

function configuration(
  overrides:
    Partial<ServerRunConfiguration> = {},
): ServerRunConfiguration {
  return {
    id: CONFIGURATION_ID,

    projectId: PROJECT_ID,

    name: 'Main research',

    entryPointFileId: 'signals',

    mode: 'research',

    environmentProfileId: null,

    resourceProfileId: null,

    parameters: {
      lookback: 252,
    },

    version: 2,

    createdAtUtc: TIMESTAMP,

    updatedAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function view(
  overrides:
    Partial<ServerRunConfigurationView> = {},
): ServerRunConfigurationView {
  return {
    configuration: configuration(),

    entryPoint: {
      status: 'available',

      path: 'signals.py',

      isAvailable: true,
    },

    workspaceRevisionId: REVISION_ID,

    ...overrides,
  }
}

function catalog(
  overrides:
    Partial<ServerRunConfigurationList> = {},
): ServerRunConfigurationList {
  return {
    projectId: PROJECT_ID,

    currentRevisionId: REVISION_ID,

    currentRevisionNumber: 5,

    items: [view()],

    ...overrides,
  }
}

function createRequest(
  overrides:
    Partial<CreateServerRunConfigurationRequest> = {},
): CreateServerRunConfigurationRequest {
  return {
    name: 'Risk research',

    entryPointFileId: 'risk',

    mode: 'model',

    environmentProfileId: null,

    resourceProfileId: null,

    expectedRevisionId: REVISION_ID,

    ...overrides,
  }
}

function updateRequest() {
  return {
    ...createRequest(),

    expectedVersion: 2,
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void

  let reject!: (error: unknown) => void

  const promise = new Promise<T>(
    (accept, decline) => {
      resolve = accept
      reject = decline
    },
  )

  return {
    promise,

    resolve,

    reject,
  }
}

function setup(
  originalCatalog = catalog(),
) {
  let currentWorkspace =
    workspaceState()

  const workspaceListeners =
    new Set<() => void>()

  const workspace = {
    getSnapshot: () =>
      currentWorkspace,

    subscribe(listener: () => void) {
      workspaceListeners.add(listener)

      return () => {
        workspaceListeners.delete(listener)
      }
    },
  }

  function setWorkspace(
    state: ServerWorkspaceState,
  ): void {
    currentWorkspace = state

    for (const listener of workspaceListeners) {
      listener()
    }
  }

  const reader = {
    list:
      vi.fn<
        RunConfigurationCatalogReader['list']
      >(),
  }

  const mutations = {
    create:
      vi.fn<
        ResearchRunConfigurationMutations['create']
      >(),

    update:
      vi.fn<
        ResearchRunConfigurationMutations['update']
      >(),

    remove:
      vi.fn<
        ResearchRunConfigurationMutations['remove']
      >(),
  }

  reader.list.mockResolvedValue(
    originalCatalog,
  )

  mutations.create.mockResolvedValue(
    configuration({
      id: NEW_CONFIGURATION_ID,

      name: 'Risk research',

      entryPointFileId: 'risk',

      mode: 'model',

      parameters: {},

      version: 0,
    }),
  )

  mutations.update.mockResolvedValue(
    configuration({
      name: 'Risk research',

      entryPointFileId: 'risk',

      mode: 'model',

      version: 3,
    }),
  )

  mutations.remove.mockResolvedValue(
    undefined,
  )

  const controller =
    createServerRunConfigurations(
      PROJECT_ID,
      workspace,
      reader,
      mutations,
    )

  return {
    workspace,

    setWorkspace,

    reader,

    mutations,

    controller,
  }
}

// ============================================================
// 2. Draft normalization
// ============================================================

describe('Server run configuration draft validation', () => {
  it('normalizes surrounding name whitespace', () => {
    expect(
      normalizeServerRunConfigurationDraft(
        createRequest({
          name: '  Risk research  ',
        }),
      ).name,
    ).toBe('Risk research')
  })

  it('rejects empty names', () => {
    expect(() =>
      normalizeServerRunConfigurationDraft(
        createRequest({
          name: '   ',
        }),
      ),
    ).toThrow('Configuration names')
  })

  it('rejects invalid entry-point identifiers', () => {
    expect(() =>
      normalizeServerRunConfigurationDraft(
        createRequest({
          entryPointFileId: '../signals.py',
        }),
      ),
    ).toThrow('entry-point identifier')
  })

  it('rejects invalid execution profile identifiers', () => {
    expect(() =>
      normalizeServerRunConfigurationDraft(
        createRequest({
          resourceProfileId: '../resources',
        }),
      ),
    ).toThrow('execution profile identifier')
  })
})

// ============================================================
// 3. Initial loading and refresh
// ============================================================

describe('Server run configuration loading', () => {
  it('starts with no authoritative catalog', () => {
    const { controller } = setup()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'idle',

      catalog: null,

      activeConfigurationId: null,

      requiresRefresh: false,
    })
  })

  it('loads the authoritative server catalog', async () => {
    const {
      controller,
      reader,
      workspace,
    } = setup()

    expect(
      await controller.refresh(),
    ).toBe(true)

    expect(reader.list)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        expect.any(AbortSignal),
      )

    expect(
      controller.getSnapshot().catalog,
    ).toEqual(catalog())

    expect(
      canMutateServerRunConfigurations(
        controller.getSnapshot(),
        workspace.getSnapshot(),
      ),
    ).toBe(true)
  })

  it('does not invent a default configuration', async () => {
    const { controller } = setup(
      catalog({
        items: [],
      }),
    )

    await controller.refresh()

    expect(
      controller.getSnapshot().catalog?.items,
    ).toEqual([])

    expect(
      controller.getSnapshot()
        .activeConfigurationId,
    ).toBeNull()
  })

  it('does not query before the workspace is loaded', async () => {
    const {
      controller,
      reader,
      setWorkspace,
    } = setup()

    setWorkspace({
      ...workspaceState(),

      status: 'loading',

      baseline: null,

      nodes: [],
    })

    expect(
      await controller.refresh(),
    ).toBe(false)

    expect(reader.list)
      .not.toHaveBeenCalled()
  })

  it('rejects a catalog from a different workspace revision', async () => {
    const {
      controller,
      reader,
    } = setup()

    reader.list.mockResolvedValueOnce(
      catalog({
        currentRevisionId:
          NEXT_REVISION_ID,

        currentRevisionNumber: 6,
      }),
    )

    expect(
      await controller.refresh(),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'error',

      requiresRefresh: true,

      error: {
        code: 'WORKSPACE_REVISION_CONFLICT',
      },
    })
  })

  it('preserves the previous catalog after a failed refresh', async () => {
    const {
      controller,
      reader,
    } = setup()

    await controller.refresh()

    reader.list.mockRejectedValueOnce(
      new Error('Connection lost'),
    )

    expect(
      await controller.refresh(),
    ).toBe(false)

    expect(
      controller.getSnapshot().catalog,
    ).toEqual(catalog())

    expect(
      controller.getSnapshot().requiresRefresh,
    ).toBe(true)
  })
})

// ============================================================
// 4. Active configuration selection
// ============================================================

describe('Server run configuration selection', () => {
  it('selects an existing persisted configuration', async () => {
    const { controller } = setup()

    await controller.refresh()

    expect(
      controller.select(CONFIGURATION_ID),
    ).toBe(true)

    expect(
      controller.getSnapshot()
        .activeConfigurationId,
    ).toBe(CONFIGURATION_ID)
  })

  it('rejects an unknown configuration', async () => {
    const { controller } = setup()

    await controller.refresh()

    expect(
      controller.select('unknown'),
    ).toBe(false)
  })

  it('supports clearing the active selection', async () => {
    const { controller } = setup()

    await controller.refresh()

    controller.select(CONFIGURATION_ID)

    expect(
      controller.select(null),
    ).toBe(true)

    expect(
      controller.getSnapshot()
        .activeConfigurationId,
    ).toBeNull()
  })

  it('preserves a selection across refresh', async () => {
    const { controller } = setup()

    await controller.refresh()

    controller.select(CONFIGURATION_ID)

    await controller.refresh()

    expect(
      controller.getSnapshot()
        .activeConfigurationId,
    ).toBe(CONFIGURATION_ID)
  })

  it('clears a selection deleted by another client', async () => {
    const {
      controller,
      reader,
    } = setup()

    await controller.refresh()

    controller.select(CONFIGURATION_ID)

    reader.list.mockResolvedValueOnce(
      catalog({
        items: [],
      }),
    )

    await controller.refresh()

    expect(
      controller.getSnapshot()
        .activeConfigurationId,
    ).toBeNull()
  })
})

// ============================================================
// 5. Configuration creation
// ============================================================

describe('Persistent configuration creation', () => {
  it('creates against the committed workspace revision', async () => {
    const {
      controller,
      reader,
      mutations,
    } = setup()

    await controller.refresh()

    const created =
      configuration({
        id: NEW_CONFIGURATION_ID,

        name: 'Risk research',

        entryPointFileId: 'risk',

        mode: 'model',

        parameters: {},

        version: 0,
      })

    reader.list.mockResolvedValueOnce(
      catalog({
        items: [
          view(),

          view({
            configuration: created,

            entryPoint: {
              status: 'available',

              path: 'risk.py',

              isAvailable: true,
            },
          }),
        ],
      }),
    )

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toEqual({
      status: 'committed',

      refreshed: true,
    })

    expect(mutations.create)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        createRequest(),
      )

    expect(
      controller.getSnapshot()
        .activeConfigurationId,
    ).toBe(NEW_CONFIGURATION_ID)

    expect(
      controller.getSnapshot().catalog?.items,
    ).toHaveLength(2)
  })

  it('rejects an unsaved Python entry point', async () => {
    const {
      controller,
      mutations,
      setWorkspace,
    } = setup()

    await controller.refresh()

    const current = workspaceState()

    setWorkspace({
      ...current,

      dirty: true,

      nodes: [
        ...current.nodes,

        {
          id: 'unsaved',

          parentId: null,

          kind: 'file',

          name: 'unsaved.py',

          content: 'x = 1',
        },
      ],
    })

    expect(
      await controller.create(
        createRequest({
          entryPointFileId: 'unsaved',
        }),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.create)
      .not.toHaveBeenCalled()
  })

  it('rejects a non-Python file', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    expect(
      await controller.create(
        createRequest({
          entryPointFileId: 'readme',
        }),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.create)
      .not.toHaveBeenCalled()
  })

  it('rejects a stale editor workspace revision', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    expect(
      await controller.create(
        createRequest({
          expectedRevisionId:
            NEXT_REVISION_ID,
        }),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.create)
      .not.toHaveBeenCalled()
  })

  it('enforces the configuration count limit', async () => {
    const {
      controller,
      workspace,
      mutations,
    } = setup(
      catalog({
        items: Array.from(
          { length: 50 },

          (_, index) =>
            view({
              configuration: configuration({
                id:
                  '77777777-7777-4777-8777-'
                  + String(index + 1)
                    .padStart(12, '0'),

                name:
                  `Configuration ${index + 1}`,
              }),
            }),
        ),
      }),
    )

    await controller.refresh()

    expect(
      canCreateServerRunConfiguration(
        controller.getSnapshot(),
        workspace.getSnapshot(),
      ),
    ).toBe(false)

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.create)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 6. Configuration updates
// ============================================================

describe('Persistent configuration updates', () => {
  it('uses the exact captured configuration version', async () => {
    const {
      controller,
      mutations,
      reader,
    } = setup()

    await controller.refresh()

    const updated = configuration({
      name: 'Risk research',

      entryPointFileId: 'risk',

      mode: 'model',

      version: 3,
    })

    reader.list.mockResolvedValueOnce(
      catalog({
        items: [
          view({
            configuration: updated,

            entryPoint: {
              status: 'available',

              path: 'risk.py',

              isAvailable: true,
            },
          }),
        ],
      }),
    )

    expect(
      await controller.update(
        {
          id: CONFIGURATION_ID,

          version: 2,
        },

        updateRequest(),
      ),
    ).toEqual({
      status: 'committed',

      refreshed: true,
    })

    expect(mutations.update)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        CONFIGURATION_ID,

        updateRequest(),
      )

    const submitted =
      mutations.update.mock.calls[0][2]

    expect(submitted)
      .not.toHaveProperty('parameters')

    expect(
      controller.getSnapshot()
        .catalog?.items[0]
        .configuration.version,
    ).toBe(3)

    expect(
      controller.getSnapshot()
        .catalog?.items[0]
        .configuration.parameters,
    ).toEqual({
      lookback: 252,
    })
  })

  it('rejects an outdated configuration version before HTTP', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    expect(
      await controller.update(
        {
          id: CONFIGURATION_ID,

          version: 1,
        },

        {
          ...updateRequest(),

          expectedVersion: 1,
        },
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.update)
      .not.toHaveBeenCalled()
  })

  it('rejects an inconsistent expected version', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    expect(
      await controller.update(
        {
          id: CONFIGURATION_ID,

          version: 2,
        },

        {
          ...updateRequest(),

          expectedVersion: 3,
        },
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.update)
      .not.toHaveBeenCalled()
  })

  it('retains an existing broken entry-point reference', async () => {
    const original = catalog({
      items: [
        view({
          configuration: configuration({
            entryPointFileId: 'missing',
          }),

          entryPoint: {
            status: 'missing',

            path: null,

            isAvailable: false,
          },
        }),
      ],
    })

    const {
      controller,
      mutations,
    } = setup(original)

    await controller.refresh()

    expect(
      await controller.update(
        {
          id: CONFIGURATION_ID,

          version: 2,
        },

        {
          ...updateRequest(),

          entryPointFileId: 'missing',
        },
      ),
    ).toMatchObject({
      status: 'committed',
    })

    expect(mutations.update)
      .toHaveBeenCalledTimes(1)
  })

  it('rejects a new broken entry-point reference', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    expect(
      await controller.update(
        {
          id: CONFIGURATION_ID,

          version: 2,
        },

        {
          ...updateRequest(),

          entryPointFileId: 'missing',
        },
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.update)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 7. Configuration deletion
// ============================================================

describe('Persistent configuration deletion', () => {
  it('deletes using the expected configuration version', async () => {
    const {
      controller,
      reader,
      mutations,
    } = setup()

    await controller.refresh()

    controller.select(CONFIGURATION_ID)

    reader.list.mockResolvedValueOnce(
      catalog({
        items: [],
      }),
    )

    expect(
      await controller.remove({
        id: CONFIGURATION_ID,

        version: 2,
      }),
    ).toEqual({
      status: 'committed',

      refreshed: true,
    })

    expect(mutations.remove)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        {
          id: CONFIGURATION_ID,

          version: 2,
        },
      )

    expect(
      controller.getSnapshot().catalog?.items,
    ).toEqual([])

    expect(
      controller.getSnapshot()
        .activeConfigurationId,
    ).toBeNull()
  })

  it('allows deletion of configurations with missing files', async () => {
    const {
      controller,
      mutations,
      reader,
    } = setup(
      catalog({
        items: [
          view({
            configuration: configuration({
              entryPointFileId: 'missing',
            }),

            entryPoint: {
              status: 'missing',

              path: null,

              isAvailable: false,
            },
          }),
        ],
      }),
    )

    await controller.refresh()

    reader.list.mockResolvedValueOnce(
      catalog({
        items: [],
      }),
    )

    expect(
      await controller.remove({
        id: CONFIGURATION_ID,

        version: 2,
      }),
    ).toMatchObject({
      status: 'committed',
    })

    expect(mutations.remove)
      .toHaveBeenCalledTimes(1)
  })

  it('rejects deletion using an outdated version', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    expect(
      await controller.remove({
        id: CONFIGURATION_ID,

        version: 1,
      }),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.remove)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 8. Workspace revision changes
// ============================================================

describe('Configuration and workspace synchronization', () => {
  it('blocks mutations when the committed workspace advances', async () => {
    const {
      controller,
      workspace,
      setWorkspace,
      mutations,
    } = setup()

    await controller.refresh()

    setWorkspace(
      workspaceState(
        NEXT_REVISION_ID,
        6,
      ),
    )

    expect(
      canMutateServerRunConfigurations(
        controller.getSnapshot(),
        workspace.getSnapshot(),
      ),
    ).toBe(false)

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.create)
      .not.toHaveBeenCalled()
  })

  it('accepts refreshed availability after a committed save', async () => {
    const {
      controller,
      reader,
      workspace,
      setWorkspace,
    } = setup()

    await controller.refresh()

    setWorkspace(
      workspaceState(
        NEXT_REVISION_ID,
        6,
      ),
    )

    reader.list.mockResolvedValueOnce(
      catalog({
        currentRevisionId:
          NEXT_REVISION_ID,

        currentRevisionNumber: 6,

        items: [
          view({
            workspaceRevisionId:
              NEXT_REVISION_ID,
          }),
        ],
      }),
    )

    expect(
      await controller.refresh(),
    ).toBe(true)

    expect(
      canMutateServerRunConfigurations(
        controller.getSnapshot(),
        workspace.getSnapshot(),
      ),
    ).toBe(true)
  })

  it('preserves broken configuration references after restoration', async () => {
    const {
      controller,
      reader,
      setWorkspace,
    } = setup()

    await controller.refresh()

    const restoredNodes =
      nodes().filter(
        (node) => node.id !== 'signals',
      )

    setWorkspace(
      workspaceState(
        NEXT_REVISION_ID,
        6,
        restoredNodes,
      ),
    )

    reader.list.mockResolvedValueOnce(
      catalog({
        currentRevisionId:
          NEXT_REVISION_ID,

        currentRevisionNumber: 6,

        items: [
          view({
            workspaceRevisionId:
              NEXT_REVISION_ID,

            entryPoint: {
              status: 'missing',

              path: null,

              isAvailable: false,
            },
          }),
        ],
      }),
    )

    await controller.refresh()

    expect(
      controller.getSnapshot().catalog?.items,
    ).toHaveLength(1)

    expect(
      controller.getSnapshot()
        .catalog?.items[0]
        .entryPoint.status,
    ).toBe('missing')
  })
})

// ============================================================
// 9. Failure classification
// ============================================================

describe('Configuration mutation failure handling', () => {
  it('preserves the catalog after a correctable rejection', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    mutations.create.mockRejectedValueOnce(
      new ResearchApiError(
        400,

        'INVALID_RUN_CONFIGURATION',

        'Invalid configuration.',
      ),
    )

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'ready',

      requiresRefresh: false,

      catalog: catalog(),
    })
  })

  it('requires refresh after a configuration version conflict', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    mutations.update.mockRejectedValueOnce(
      new ResearchApiError(
        409,

        'RUN_CONFIGURATION_VERSION_CONFLICT',

        'Configuration changed.',
      ),
    )

    expect(
      await controller.update(
        {
          id: CONFIGURATION_ID,

          version: 2,
        },

        updateRequest(),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'error',

      requiresRefresh: true,
    })
  })

  it('requires refresh after a workspace revision conflict', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    mutations.create.mockRejectedValueOnce(
      new ResearchApiError(
        409,

        'WORKSPACE_REVISION_CONFLICT',

        'Workspace changed.',
      ),
    )

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(
      controller.getSnapshot()
        .requiresRefresh,
    ).toBe(true)
  })

  it('marks an interrupted write as uncertain', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    mutations.create.mockRejectedValueOnce(
      new Error('Connection lost'),
    )

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toMatchObject({
      status: 'uncertain',
    })

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'error',

      requiresRefresh: true,
    })

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.create)
      .toHaveBeenCalledTimes(1)
  })

  it('distinguishes a committed write from a failed refresh', async () => {
    const {
      controller,
      reader,
      mutations,
    } = setup()

    await controller.refresh()

    reader.list.mockRejectedValueOnce(
      new Error(
        'Catalog refresh unavailable',
      ),
    )

    expect(
      await controller.create(
        createRequest(),
      ),
    ).toEqual({
      status: 'committed',

      refreshed: false,
    })

    expect(
      controller.getSnapshot()
        .requiresRefresh,
    ).toBe(true)

    expect(mutations.create)
      .toHaveBeenCalledTimes(1)
  })

  it('allows further operations after authoritative refresh', async () => {
    const {
      controller,
      mutations,
      workspace,
    } = setup()

    await controller.refresh()

    mutations.create.mockRejectedValueOnce(
      new Error('Connection lost'),
    )

    await controller.create(
      createRequest(),
    )

    expect(
      await controller.refresh(),
    ).toBe(true)

    expect(
      canMutateServerRunConfigurations(
        controller.getSnapshot(),
        workspace.getSnapshot(),
      ),
    ).toBe(true)
  })
})

// ============================================================
// 10. Concurrency and cancellation
// ============================================================

describe('Configuration request lifecycle', () => {
  it('prevents simultaneous configuration mutations', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    const pending =
      deferred<ServerRunConfiguration>()

    mutations.create.mockReturnValueOnce(
      pending.promise,
    )

    const operation =
      controller.create(
        createRequest(),
      )

    expect(
      controller.getSnapshot().status,
    ).toBe('mutating')

    expect(
      await controller.remove({
        id: CONFIGURATION_ID,

        version: 2,
      }),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(
      await controller.refresh(),
    ).toBe(false)

    expect(mutations.remove)
      .not.toHaveBeenCalled()

    pending.resolve(
      configuration({
        id: NEW_CONFIGURATION_ID,

        version: 0,
      }),
    )

    expect(
      await operation,
    ).toMatchObject({
      status: 'committed',
    })
  })

  it('ignores a superseded catalog response', async () => {
    const {
      controller,
      reader,
    } = setup()

    const pending =
      deferred<ServerRunConfigurationList>()

    const newer = catalog({
      items: [
        view({
          configuration: configuration({
            version: 3,
          }),
        }),
      ],
    })

    reader.list
      .mockReturnValueOnce(
        pending.promise,
      )
      .mockResolvedValueOnce(
        newer,
      )

    const first =
      controller.refresh()

    expect(
      await controller.refresh(),
    ).toBe(true)

    pending.resolve(
      catalog(),
    )

    expect(await first)
      .toBe(false)

    expect(
      controller.getSnapshot().catalog,
    ).toEqual(newer)
  })

  it('does not publish a cancelled catalog response', async () => {
    const {
      controller,
      reader,
    } = setup()

    const pending =
      deferred<ServerRunConfigurationList>()

    reader.list.mockReturnValueOnce(
      pending.promise,
    )

    const operation =
      controller.refresh()

    controller.cancelRead()

    pending.resolve(
      catalog(),
    )

    expect(await operation)
      .toBe(false)

    expect(
      controller.getSnapshot().catalog,
    ).toBeNull()
  })
  describe('Configuration parameter forwarding', () => {
  it('preserves explicitly supplied creation parameters', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    const request = createRequest({
      parametersJson:
        '{"lookback":252}',
    })

    await controller.create(request)

    expect(mutations.create)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        request,
      )
  })

  it('preserves explicitly supplied replacement parameters', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    await controller.update(
      {
        id: CONFIGURATION_ID,

        version: 2,
      },

      {
        ...updateRequest(),

        parametersJson: '{}',
      },
    )

    expect(mutations.update)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        CONFIGURATION_ID,

        {
          ...updateRequest(),

          parametersJson: '{}',
        },
      )
  })

  it('rejects invalid parameters before mutation', async () => {
    const {
      controller,
      mutations,
    } = setup()

    await controller.refresh()

    expect(
      await controller.create(
        createRequest({
          parametersJson:
            '{"x":1,"x":2}',
        }),
      ),
    ).toMatchObject({
      status: 'rejected',
    })

    expect(mutations.create)
      .not.toHaveBeenCalled()
  })
})
}
)
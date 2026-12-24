import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  canEditServerWorkspace,
  canSaveServerWorkspace,
  createServerResearchWorkspace,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerWorkspacePersistence,
} from '../hooks/useServerResearchWorkspace'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ServerWorkspaceSnapshot,
  ServerWorkspaceSaveResult,
} from '../api/researchWorkspaceAdapter'

import type {
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const TIMESTAMP =
  '2026-12-02T10:00:00Z'

function revisionId(number: number): string {
  return (
    '22222222-2222-4222-8222-'
    + number.toString(16).padStart(12, '0')
  )
}

function nodes(
  content = 'lookback = 20\n',
): WorkspaceNode[] {
  return [
    {
      id: 'src',
      parentId: null,
      name: 'src',
      kind: 'folder',
    },
    {
      id: 'main',
      parentId: 'src',
      name: 'main.py',
      kind: 'file',
      content,
    },
  ]
}

function snapshot(
  number = 1,
  content = 'lookback = 20\n',
): ServerWorkspaceSnapshot {
  return {
    project: {
      id: PROJECT_ID,
      name: 'Quantitative Research',
      template: 'modular',

      blueprintVersion: '1.0',

      currentRevisionId:
        number === 0
          ? null
          : revisionId(number),

      currentRevisionNumber: number,

      version: number,

      createdAtUtc: TIMESTAMP,
      updatedAtUtc: TIMESTAMP,
    },

    revision:
      number === 0
        ? null
        : {
            id: revisionId(number),
            projectId: PROJECT_ID,
            revisionNumber: number,
            formatVersion: '1.0',

            archiveDigest:
              `sha256:${number.toString(16).padStart(64, '0')}`,

            compressedSizeBytes: 500,
            uncompressedSizeBytes: 1000,
            entryCount: 3,

            createdAtUtc: TIMESTAMP,
          },

    nodes:
      number === 0
        ? []
        : nodes(content),
  }
}

function saveResult(
  number = 2,
  content = 'lookback = 50\n',
  createdNewRevision = true,
): ServerWorkspaceSaveResult {
  const saved = snapshot(number, content)

  if (!saved.revision) {
    throw new Error(
      'A saved workspace must have a revision.',
    )
  }

  return {
    ...saved,
    revision: saved.revision,
    createdNewRevision,
  }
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
  const persistence = {
    load:
      vi.fn<
        ServerWorkspacePersistence['load']
      >(),

    save:
      vi.fn<
        ServerWorkspacePersistence['save']
      >(),
  }

  const controller =
    createServerResearchWorkspace(
      PROJECT_ID,
      persistence,
    )

  return {
    persistence,
    controller,
  }
}

async function readyWorkspace() {
  const context = setup()

  context.persistence.load.mockResolvedValueOnce(
    snapshot(),
  )

  await context.controller.load()

  return context
}

// ============================================================
// 2. Initialization and loading
// ============================================================

describe('Server workspace initialization', () => {
  it('starts without an authoritative workspace', () => {
    const { controller } = setup()

    expect(
      controller.getSnapshot(),
    ).toEqual({
      projectId: PROJECT_ID,
      status: 'idle',
      baseline: null,
      nodes: [],
      dirty: false,
      error: null,
      requiresReload: true,
    })
  })

  it('does not permit editing before loading', () => {
    const { controller } = setup()

    expect(
      controller.replaceNodes(nodes()),
    ).toBe(false)

    expect(
      canEditServerWorkspace(
        controller.getSnapshot(),
      ),
    ).toBe(false)
  })

  it('does not save before loading', async () => {
    const {
      controller,
      persistence,
    } = setup()

    await expect(
      controller.save(),
    ).resolves.toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })

  it('loads the server workspace', async () => {
    const {
      controller,
      persistence,
    } = setup()

    persistence.load.mockResolvedValueOnce(
      snapshot(),
    )

    await expect(
      controller.load(),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'ready',
      baseline: snapshot(),
      nodes: nodes(),
      dirty: false,
      error: null,
      requiresReload: false,
    })

    expect(persistence.load)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        expect.any(AbortSignal),
      )
  })

  it('separates editable nodes from the saved baseline', async () => {
    const { controller } =
      await readyWorkspace()

    const state =
      controller.getSnapshot()

    expect(state.nodes)
      .not.toBe(state.baseline?.nodes)

    expect(state.nodes[0])
      .not.toBe(state.baseline?.nodes[0])
  })

  it('publishes a loading state', async () => {
    const {
      controller,
      persistence,
    } = setup()

    const pending =
      deferred<ServerWorkspaceSnapshot>()

    persistence.load.mockReturnValueOnce(
      pending.promise,
    )

    const loading =
      controller.load()

    expect(
      controller.getSnapshot().status,
    ).toBe('loading')

    pending.resolve(snapshot())

    await loading

    expect(
      controller.getSnapshot().status,
    ).toBe('ready')
  })

  it('does not start simultaneous loads', async () => {
    const {
      controller,
      persistence,
    } = setup()

    const pending =
      deferred<ServerWorkspaceSnapshot>()

    persistence.load.mockReturnValueOnce(
      pending.promise,
    )

    const loading =
      controller.load()

    await expect(
      controller.load(),
    ).resolves.toBe(false)

    expect(persistence.load)
      .toHaveBeenCalledTimes(1)

    pending.resolve(snapshot())

    await loading
  })

  it('reports an initial load failure', async () => {
    const {
      controller,
      persistence,
    } = setup()

    persistence.load.mockRejectedValueOnce(
      new ResearchApiError(
        404,
        'PROJECT_NOT_FOUND',
        'Project not found.',
      ),
    )

    await expect(
      controller.load(),
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'error',
      baseline: null,
      requiresReload: true,

      error: {
        status: 404,
        code: 'PROJECT_NOT_FOUND',
      },
    })
  })

  it('recovers from an initial load failure', async () => {
    const {
      controller,
      persistence,
    } = setup()

    persistence.load
      .mockRejectedValueOnce(
        new ResearchApiError(
          503,
          'HTTP_503',
          'Unavailable.',
        ),
      )
      .mockResolvedValueOnce(
        snapshot(),
      )

    await controller.load()

    await expect(
      controller.load(),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot().error,
    ).toBeNull()
  })
})

// ============================================================
// 3. Working copy and dirty state
// ============================================================

describe('Server workspace working copy', () => {
  it('marks changed source as dirty', async () => {
    const { controller } =
      await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      dirty: true,
      nodes: nodes('lookback = 50\n'),
      baseline: snapshot(),
    })
  })

  it('becomes clean when edits are reverted', async () => {
    const { controller } =
      await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    controller.replaceNodes(
      nodes(),
    )

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })

  it('does not mark unchanged source as dirty', async () => {
    const { controller } =
      await readyWorkspace()

    expect(
      controller.replaceNodes(nodes()),
    ).toBe(false)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })

  it('ignores node array ordering', async () => {
    const { controller } =
      await readyWorkspace()

    expect(
      controller.replaceNodes(
        nodes().reverse(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })

  it('detects renamed files', async () => {
    const { controller } =
      await readyWorkspace()

    controller.updateNodes(
      (previous) =>
        previous.map(
          (node) =>
            node.id === 'main'
              ? {
                  ...node,
                  name: 'research.py',
                }
              : node,
        ),
    )

    expect(
      controller.getSnapshot().dirty,
    ).toBe(true)
  })

  it('detects removed files', async () => {
    const { controller } =
      await readyWorkspace()

    controller.updateNodes(
      (previous) =>
        previous.filter(
          (node) => node.id !== 'main',
        ),
    )

    expect(
      controller.getSnapshot().dirty,
    ).toBe(true)
  })

  it('detects newly created files', async () => {
    const { controller } =
      await readyWorkspace()

    controller.updateNodes(
      (previous) => [
        ...previous,
        {
          id: 'signals',
          parentId: 'src',
          name: 'signals.py',
          kind: 'file',
          content: '',
        },
      ],
    )

    expect(
      controller.getSnapshot().nodes,
    ).toHaveLength(3)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(true)
  })

  it('uses the latest working copy for functional updates', async () => {
    const { controller } =
      await readyWorkspace()

    controller.updateNodes(
      (previous) => [
        ...previous,
        {
          id: 'signals',
          parentId: null,
          name: 'signals.py',
          kind: 'file',
          content: '',
        },
      ],
    )

    controller.updateNodes(
      (previous) => [
        ...previous,
        {
          id: 'model',
          parentId: null,
          name: 'model.py',
          kind: 'file',
          content: '',
        },
      ],
    )

    expect(
      controller.getSnapshot().nodes,
    ).toHaveLength(4)
  })

  it('does not retain external node references', async () => {
    const { controller } =
      await readyWorkspace()

    const external =
      nodes('lookback = 50\n')

    controller.replaceNodes(external)

    external[1].name = 'external.py'

    expect(
      controller.getSnapshot().nodes[1].name,
    ).toBe('main.py')
  })

  it('rejects invalid working copy hierarchies', async () => {
    const { controller } =
      await readyWorkspace()

    const previous =
      controller.getSnapshot()

    expect(() =>
      controller.replaceNodes([
        {
          id: 'orphan',
          parentId: 'missing-folder',
          name: 'main.py',
          kind: 'file',
          content: '',
        },
      ]),
    ).toThrow(ResearchApiError)

    expect(
      controller.getSnapshot(),
    ).toBe(previous)
  })
})

// ============================================================
// 4. Successful workspace saves
// ============================================================

describe('Server workspace saving', () => {
  it('avoids unnecessary saves for clean workspaces', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    await expect(
      controller.save(),
    ).resolves.toBe(true)

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })

  it('saves against the last confirmed revision', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const edited =
      nodes('lookback = 50\n')

    controller.replaceNodes(edited)

    persistence.save.mockResolvedValueOnce(
      saveResult(),
    )

    await expect(
      controller.save(),
    ).resolves.toBe(true)

    expect(persistence.save)
      .toHaveBeenCalledWith(
        snapshot(),
        edited,
      )
  })

  it('advances the saved baseline after success', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockResolvedValueOnce(
      saveResult(),
    )

    await controller.save()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'ready',

      baseline: snapshot(
        2,
        'lookback = 50\n',
      ),

      nodes: nodes(
        'lookback = 50\n',
      ),

      dirty: false,
      error: null,
      requiresReload: false,
    })
  })

  it('publishes saving while the request is pending', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    expect(
      controller.getSnapshot().status,
    ).toBe('saving')

    pending.resolve(saveResult())

    await saving

    expect(
      controller.getSnapshot().status,
    ).toBe('ready')
  })

  it('supports an initial save without an existing revision', async () => {
    const {
      controller,
      persistence,
    } = setup()

    persistence.load.mockResolvedValueOnce(
      snapshot(0),
    )

    await controller.load()

    expect(
      canSaveServerWorkspace(
        controller.getSnapshot(),
      ),
    ).toBe(true)

    controller.replaceNodes(nodes())

    persistence.save.mockResolvedValueOnce(
      saveResult(
        1,
        'lookback = 20\n',
      ),
    )

    await expect(
      controller.save(),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot()
        .baseline?.revision?.revisionNumber,
    ).toBe(1)
  })

  it('uses the new revision for subsequent saves', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save
      .mockResolvedValueOnce(
        saveResult(),
      )
      .mockResolvedValueOnce(
        saveResult(
          3,
          'lookback = 100\n',
        ),
      )

    await controller.save()

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    await controller.save()

    expect(persistence.save)
      .toHaveBeenNthCalledWith(
        2,

        snapshot(
          2,
          'lookback = 50\n',
        ),

        nodes(
          'lookback = 100\n',
        ),
      )
  })
})

// ============================================================
// 5. Edits during asynchronous saves
// ============================================================

describe('Server workspace concurrent editing', () => {
  it('allows editing while a save is pending', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    expect(
      canEditServerWorkspace(
        controller.getSnapshot(),
      ),
    ).toBe(true)

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    pending.resolve(saveResult())

    await saving

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(
      nodes('lookback = 100\n'),
    )
  })

  it('preserves edits made after the submitted snapshot', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    pending.resolve(saveResult())

    await saving

    const state =
      controller.getSnapshot()

    expect(state.baseline?.nodes)
      .toEqual(
        nodes('lookback = 50\n'),
      )

    expect(state.nodes)
      .toEqual(
        nodes('lookback = 100\n'),
      )

    expect(state.dirty).toBe(true)

    expect(state.baseline?.revision?.revisionNumber)
      .toBe(2)
  })

  it('recalculates dirty state against the newly saved baseline', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    // Revert to the old baseline before the
    // server confirms the new saved snapshot.
    controller.replaceNodes(nodes())

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)

    pending.resolve(saveResult())

    await saving

    // The server now contains lookback = 50.
    // The working copy contains lookback = 20.
    expect(
      controller.getSnapshot().dirty,
    ).toBe(true)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(nodes())
  })

  it('becomes clean if subsequent edits match the saved snapshot', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    pending.resolve(saveResult())

    await saving

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })

  it('preserves new files created during a pending save', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    controller.updateNodes(
      (previous) => [
        ...previous,
        {
          id: 'model',
          parentId: null,
          name: 'model.py',
          kind: 'file',
          content: 'model = None\n',
        },
      ],
    )

    pending.resolve(saveResult())

    await saving

    const state =
      controller.getSnapshot()

    expect(state.nodes)
      .toHaveLength(3)

    expect(state.baseline?.nodes)
      .toHaveLength(2)

    expect(state.dirty).toBe(true)
  })
})

// ============================================================
// 6. Operation serialization
// ============================================================

describe('Server workspace operation serialization', () => {
  it('prevents simultaneous saves', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    await expect(
      controller.save(),
    ).resolves.toBe(false)

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)

    pending.resolve(saveResult())

    await saving
  })

  it('prevents loading while saving', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    await expect(
      controller.load({
        discardChanges: true,
      }),
    ).resolves.toBe(false)

    expect(persistence.load)
      .toHaveBeenCalledTimes(1)

    pending.resolve(saveResult())

    await saving
  })

  it('prevents editing during an active load', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSnapshot>()

    persistence.load.mockReturnValueOnce(
      pending.promise,
    )

    const loading =
      controller.load()

    expect(
      controller.replaceNodes(
        nodes('lookback = 50\n'),
      ),
    ).toBe(false)

    pending.resolve(snapshot())

    await loading
  })

  it('does not save while a load is pending', async () => {
    const {
      controller,
      persistence,
    } = setup()

    const pending =
      deferred<ServerWorkspaceSnapshot>()

    persistence.load.mockReturnValueOnce(
      pending.promise,
    )

    const loading =
      controller.load()

    await expect(
      controller.save(),
    ).resolves.toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()

    pending.resolve(snapshot())

    await loading
  })
})

// ============================================================
// 7. Revision conflicts
// ============================================================

describe('Server workspace revision conflicts', () => {
  it.each([
    'WORKSPACE_REVISION_CONFLICT',
    'PROJECT_VERSION_CONFLICT',
  ])(
    'preserves local edits after %s',
    async (code) => {
      const {
        controller,
        persistence,
      } = await readyWorkspace()

      const edited =
        nodes('lookback = 50\n')

      controller.replaceNodes(edited)

      persistence.save.mockRejectedValueOnce(
        new ResearchApiError(
          409,
          code,
          'The project has changed.',
        ),
      )

      await expect(
        controller.save(),
      ).resolves.toBe(false)

      expect(
        controller.getSnapshot(),
      ).toMatchObject({
        status: 'conflict',

        baseline: snapshot(),
        nodes: edited,

        dirty: true,
        requiresReload: true,

        error: {
          status: 409,
          code,
        },
      })
    },
  )

  it('blocks another save after a revision conflict', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'WORKSPACE_REVISION_CONFLICT',
        'Conflict.',
      ),
    )

    await controller.save()

    await expect(
      controller.save(),
    ).resolves.toBe(false)

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)

    expect(
      canSaveServerWorkspace(
        controller.getSnapshot(),
      ),
    ).toBe(false)
  })

  it('preserves the conflict after further editing', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'WORKSPACE_REVISION_CONFLICT',
        'Conflict.',
      ),
    )

    await controller.save()

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      nodes: nodes('lookback = 100\n'),

      status: 'conflict',
      dirty: true,
      requiresReload: true,

      error: {
        code: 'WORKSPACE_REVISION_CONFLICT',
      },
    })
  })

  it('does not allow unresolved conflicts to be dismissed', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'WORKSPACE_REVISION_CONFLICT',
        'Conflict.',
      ),
    )

    await controller.save()

    expect(
      controller.clearError(),
    ).toBe(false)

    expect(
      controller.getSnapshot().error,
    ).not.toBeNull()
  })
})

// ============================================================
// 8. Explicitly rejected save requests
// ============================================================

describe('Server workspace recoverable save errors', () => {
  it.each([
    [0, 'INVALID_WORKSPACE_REQUEST'],
    [0, 'INVALID_REQUEST_BODY'],
    [0, 'INVALID_CLIENT_ARGUMENT'],
    [400, 'INVALID_WORKSPACE'],
    [400, 'INVALID_CSRF_TOKEN'],
    [413, 'WORKSPACE_ARCHIVE_LIMIT_EXCEEDED'],
    [413, 'WORKSPACE_REQUEST_TOO_LARGE'],
    [415, 'UNSUPPORTED_CONTENT_TYPE'],
  ] as const)(
    'preserves editable source after HTTP %i / %s',
    async (status, code) => {
      const {
        controller,
        persistence,
      } = await readyWorkspace()

      const edited =
        nodes('lookback = 50\n')

      controller.replaceNodes(edited)

      persistence.save.mockRejectedValueOnce(
        new ResearchApiError(
          status,
          code,
          'Save rejected.',
        ),
      )

      await expect(
        controller.save(),
      ).resolves.toBe(false)

      expect(
        controller.getSnapshot(),
      ).toMatchObject({
        status: 'ready',

        baseline: snapshot(),
        nodes: edited,

        dirty: true,
        requiresReload: false,

        error: {
          status,
          code,
        },
      })

      expect(
        canSaveServerWorkspace(
          controller.getSnapshot(),
        ),
      ).toBe(true)
    },
  )

  it('allows a corrected workspace to be saved', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save
      .mockRejectedValueOnce(
        new ResearchApiError(
          400,
          'INVALID_WORKSPACE',
          'Invalid workspace.',
        ),
      )
      .mockResolvedValueOnce(
        saveResult(
          2,
          'lookback = 100\n',
        ),
      )

    await controller.save()

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    expect(
      controller.getSnapshot().error,
    ).toBeNull()

    await expect(
      controller.save(),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })

  it('allows a recoverable error to be dismissed', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        400,
        'INVALID_WORKSPACE',
        'Invalid workspace.',
      ),
    )

    await controller.save()

    expect(
      controller.clearError(),
    ).toBe(true)

    expect(
      controller.getSnapshot().error,
    ).toBeNull()

    expect(
      controller.getSnapshot().dirty,
    ).toBe(true)
  })
})

// ============================================================
// 9. Uncertain mutation outcomes
// ============================================================

describe('Server workspace uncertain saves', () => {
  it.each([
    [0, 'NETWORK_ERROR'],
    [0, 'INVALID_WORKSPACE_RESPONSE'],
    [200, 'INVALID_JSON_RESPONSE'],
    [401, 'UNAUTHORIZED'],
    [403, 'FORBIDDEN'],
    [404, 'PROJECT_NOT_FOUND'],
    [500, 'HTTP_500'],
    [503, 'HTTP_503'],
  ] as const)(
    'blocks further saves after HTTP %i / %s',
    async (status, code) => {
      const {
        controller,
        persistence,
      } = await readyWorkspace()

      const edited =
        nodes('lookback = 50\n')

      controller.replaceNodes(edited)

      persistence.save.mockRejectedValueOnce(
        new ResearchApiError(
          status,
          code,
          'Unable to confirm save.',
        ),
      )

      await expect(
        controller.save(),
      ).resolves.toBe(false)

      expect(
        controller.getSnapshot(),
      ).toMatchObject({
        status: 'error',

        baseline: snapshot(),
        nodes: edited,

        dirty: true,
        requiresReload: true,

        error: {
          status,
          code,
        },
      })

      await expect(
        controller.save(),
      ).resolves.toBe(false)

      expect(persistence.save)
        .toHaveBeenCalledTimes(1)
    },
  )

  it('treats unexpected exceptions conservatively', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockRejectedValueOnce(
      new Error('Unexpected failure.'),
    )

    await controller.save()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      status: 'error',
      requiresReload: true,
      dirty: true,

      error: {
        code: 'UNEXPECTED_WORKSPACE_ERROR',
      },
    })
  })

  it('preserves edits made during a failed save', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const pending =
      deferred<ServerWorkspaceSaveResult>()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const saving =
      controller.save()

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    pending.reject(
      new ResearchApiError(
        0,
        'NETWORK_ERROR',
        'Connection interrupted.',
      ),
    )

    await saving

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      baseline: snapshot(),

      nodes: nodes(
        'lookback = 100\n',
      ),

      dirty: true,
      requiresReload: true,
    })
  })
})

// ============================================================
// 10. Explicit reload and discard behavior
// ============================================================

describe('Server workspace reload protection', () => {
  it('reloads a clean workspace', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const updated =
      snapshot(
        2,
        'lookback = 100\n',
      )

    persistence.load.mockResolvedValueOnce(
      updated,
    )

    await expect(
      controller.load(),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      baseline: updated,
      nodes: updated.nodes,
      dirty: false,
    })
  })

  it('refuses to silently discard unsaved changes', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    await expect(
      controller.load(),
    ).resolves.toBe(false)

    expect(persistence.load)
      .toHaveBeenCalledTimes(1)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(true)
  })

  it('supports an explicitly confirmed discard and reload', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    const remote =
      snapshot(
        2,
        'lookback = 100\n',
      )

    persistence.load.mockResolvedValueOnce(
      remote,
    )

    await expect(
      controller.load({
        discardChanges: true,
      }),
    ).resolves.toBe(true)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      baseline: remote,
      nodes: remote.nodes,
      dirty: false,
      status: 'ready',
      requiresReload: false,
    })
  })

  it('preserves unsaved changes when an authorized reload fails', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    const edited =
      nodes('lookback = 50\n')

    controller.replaceNodes(edited)

    persistence.load.mockRejectedValueOnce(
      new ResearchApiError(
        503,
        'HTTP_503',
        'Unavailable.',
      ),
    )

    await expect(
      controller.load({
        discardChanges: true,
      }),
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      baseline: snapshot(),

      nodes: edited,

      dirty: true,
      status: 'error',
      requiresReload: true,
    })
  })

  it('allows saving again following explicit conflict reconciliation', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'WORKSPACE_REVISION_CONFLICT',
        'Conflict.',
      ),
    )

    await controller.save()

    const remote =
      snapshot(
        2,
        'lookback = 100\n',
      )

    persistence.load.mockResolvedValueOnce(
      remote,
    )

    await controller.load({
      discardChanges: true,
    })

    controller.replaceNodes(
      nodes('lookback = 200\n'),
    )

    persistence.save.mockResolvedValueOnce(
      saveResult(
        3,
        'lookback = 200\n',
      ),
    )

    await expect(
      controller.save(),
    ).resolves.toBe(true)

    expect(persistence.save)
      .toHaveBeenNthCalledWith(
        2,
        remote,
        nodes('lookback = 200\n'),
      )
  })
})

// ============================================================
// 11. Cancellation and stale responses
// ============================================================

describe('Server workspace load cancellation', () => {
  it('cancels an active load', async () => {
    const {
      controller,
      persistence,
    } = setup()

    const pending =
      deferred<ServerWorkspaceSnapshot>()

    persistence.load.mockReturnValueOnce(
      pending.promise,
    )

    const loading =
      controller.load()

    const signal =
      persistence.load.mock.calls[0][1]

    controller.cancelLoad()

    expect(signal?.aborted)
      .toBe(true)

    expect(
      controller.getSnapshot().status,
    ).toBe('idle')

    pending.resolve(snapshot())

    await expect(
      loading,
    ).resolves.toBe(false)

    expect(
      controller.getSnapshot().baseline,
    ).toBeNull()
  })

  it('ignores stale responses after a newer load succeeds', async () => {
    const {
      controller,
      persistence,
    } = setup()

    const oldRequest =
      deferred<ServerWorkspaceSnapshot>()

    const newer =
      snapshot(
        3,
        'lookback = 100\n',
      )

    persistence.load
      .mockReturnValueOnce(
        oldRequest.promise,
      )
      .mockResolvedValueOnce(
        newer,
      )

    const oldLoad =
      controller.load()

    controller.cancelLoad()

    await controller.load()

    oldRequest.resolve(snapshot())

    await oldLoad

    expect(
      controller.getSnapshot().baseline,
    ).toEqual(newer)
  })

  it('preserves the working copy when a reload is cancelled', async () => {
    const {
      controller,
      persistence,
    } = await readyWorkspace()

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    const previous =
      controller.getSnapshot()

    const pending =
      deferred<ServerWorkspaceSnapshot>()

    persistence.load.mockReturnValueOnce(
      pending.promise,
    )

    const loading =
      controller.load({
        discardChanges: true,
      })

    controller.cancelLoad()

    expect(
      controller.getSnapshot(),
    ).toBe(previous)

    pending.resolve(
      snapshot(2),
    )

    await loading

    expect(
      controller.getSnapshot(),
    ).toBe(previous)
  })

  it('ignores cancelled load errors', async () => {
    const {
      controller,
      persistence,
    } = setup()

    const pending =
      deferred<ServerWorkspaceSnapshot>()

    persistence.load.mockReturnValueOnce(
      pending.promise,
    )

    const loading =
      controller.load()

    controller.cancelLoad()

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
// 12. React observable state contract
// ============================================================

describe('Server workspace subscriptions', () => {
  it('notifies listeners on state transitions', async () => {
    const {
      controller,
      persistence,
    } = setup()

    const listener = vi.fn()

    const unsubscribe =
      controller.subscribe(listener)

    persistence.load.mockResolvedValueOnce(
      snapshot(),
    )

    await controller.load()

    expect(listener)
      .toHaveBeenCalledTimes(2)

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    expect(listener)
      .toHaveBeenCalledTimes(3)

    unsubscribe()

    controller.replaceNodes(
      nodes('lookback = 100\n'),
    )

    expect(listener)
      .toHaveBeenCalledTimes(3)
  })

  it('preserves snapshot identity without a state change', async () => {
    const { controller } =
      await readyWorkspace()

    const original =
      controller.getSnapshot()

    controller.replaceNodes(nodes())

    expect(
      controller.getSnapshot(),
    ).toBe(original)
  })

  it('reports save availability for a dirty workspace', async () => {
    const { controller } =
      await readyWorkspace()

    expect(
      canSaveServerWorkspace(
        controller.getSnapshot(),
      ),
    ).toBe(false)

    controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    expect(
      canSaveServerWorkspace(
        controller.getSnapshot(),
      ),
    ).toBe(true)
  })

  it('keeps separate controllers isolated', async () => {
    const first =
      await readyWorkspace()

    const second =
      await readyWorkspace()

    first.controller.replaceNodes(
      nodes('lookback = 50\n'),
    )

    expect(
      first.controller.getSnapshot().dirty,
    ).toBe(true)

    expect(
      second.controller.getSnapshot().dirty,
    ).toBe(false)

    expect(
      second.controller.getSnapshot().nodes,
    ).toEqual(nodes())
  })
})
describe('Native run publication refresh', () => {
  it('loads the committed revision and generated file into the clean project tree', async () => {
    const { controller, persistence } = await readyWorkspace()
    const updated = snapshot(2)
    updated.nodes.push({id:'csv', kind:'file', name:'result.csv', parentId:'src', content:'price\n100\n'})
    persistence.load.mockResolvedValueOnce(updated)
    expect(await controller.refreshAfterRun()).toBe(true)
    expect(controller.getSnapshot().baseline?.revision?.id).toBe(revisionId(2))
    expect(controller.getSnapshot().nodes).toContainEqual(updated.nodes.at(-1))
    expect(controller.getSnapshot().dirty).toBe(false)
  })

  it('preserves unsaved edits and disallows an overwrite when a run advances the revision', async () => {
    const { controller, persistence } = await readyWorkspace()
    controller.replaceNodes(nodes('local edit\n'))
    persistence.load.mockResolvedValueOnce(snapshot(2, 'run edit\n'))
    expect(await controller.refreshAfterRun()).toBe(false)
    expect(controller.getSnapshot().nodes).toEqual(nodes('local edit\n'))
    expect(controller.getSnapshot().status).toBe('conflict')
    expect(controller.getSnapshot().requiresReload).toBe(true)
  })

  it('does not discard dirty edits when a terminal run has made no revision', async () => {
    const { controller, persistence } = await readyWorkspace()
    controller.replaceNodes(nodes('local edit\n'))
    persistence.load.mockResolvedValueOnce(snapshot())
    expect(await controller.refreshAfterRun()).toBe(true)
    expect(controller.getSnapshot().dirty).toBe(true)
    expect(controller.getSnapshot().nodes).toEqual(nodes('local edit\n'))
  })
})

import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  canRestoreResearchRevision,
  createServerResearchWorkspace,
} from '../hooks/useServerResearchWorkspace'

import type {
  ResearchRevisionRestoreSource,
  ServerWorkspacePersistence,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerWorkspaceSnapshot,
} from '../api/researchWorkspaceAdapter'

import type {
  ResearchWorkspaceRevisionResponse,
} from '../api/researchContracts'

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

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const TIMESTAMP =
  '2026-12-03T12:00:00Z'

function revisionId(number: number): string {
  return (
    '33333333-3333-4333-8333-'
    + String(number).padStart(12, '0')
  )
}

function revision(
  number: number,
): ResearchWorkspaceRevisionResponse {
  return {
    id: revisionId(number),

    projectId: PROJECT_ID,

    revisionNumber: number,

    formatVersion: '1.0',

    archiveDigest:
      `sha256:${'a'.repeat(64)}`,

    compressedSizeBytes: 1024,

    uncompressedSizeBytes: 4096,

    entryCount: 2,

    createdAtUtc: TIMESTAMP,
  }
}

function nodes(
  lookback: number,
): WorkspaceNode[] {
  return [
    {
      id: 'signals',

      parentId: null,

      kind: 'file',

      name: 'signals.py',

      content: `lookback = ${lookback}\n`,
    },
  ]
}

function workspace(
  number: number,

  source: WorkspaceNode[],
): ServerWorkspaceSnapshot & {
  revision: ResearchWorkspaceRevisionResponse
} {
  return {
    project: {
      id: PROJECT_ID,

      name: 'Revision restoration research',

      template: 'blank',

      blueprintVersion: '1.0',

      currentRevisionId: revisionId(number),

      currentRevisionNumber: number,

      version: number,

      createdAtUtc: TIMESTAMP,

      updatedAtUtc: TIMESTAMP,
    },

    revision: revision(number),

    nodes: structuredClone(source),
  }
}

function historical(
  number = 2,

  source = nodes(20),
): ResearchRevisionRestoreSource {
  return {
    revision: revision(number),

    nodes: structuredClone(source),
  }
}

function saved(
  number: number,

  source: WorkspaceNode[],

  createdNewRevision = true,
) {
  return {
    ...workspace(number, source),

    createdNewRevision,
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

async function setup() {
  const original =
    workspace(5, nodes(50))

  const source =
    historical()

  const persistence = {
    load:
      vi.fn<ServerWorkspacePersistence['load']>(),

    save:
      vi.fn<ServerWorkspacePersistence['save']>(),
  }

  persistence.load.mockResolvedValue(
    original,
  )

  persistence.save.mockResolvedValue(
    saved(6, source.nodes),
  )

  const controller =
    createServerResearchWorkspace(
      PROJECT_ID,
      persistence,
    )

  expect(
    await controller.load(),
  ).toBe(true)

  return {
    original,

    source,

    persistence,

    controller,
  }
}

// ============================================================
// 2. Restoration eligibility
// ============================================================

describe('Research revision restoration eligibility', () => {
  it('allows restoration from a clean workspace', async () => {
    const {
      controller,
      source,
    } = await setup()

    expect(
      canRestoreResearchRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(true)
  })

  it('rejects restoration when there are unsaved changes', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    controller.replaceNodes(
      nodes(100),
    )

    const expected =
      controller.getSnapshot()

    expect(expected.dirty)
      .toBe(true)

    expect(
      await controller.restoreRevision(
        expected,
        source,
      ),
    ).toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(nodes(100))
  })

  it('rejects restoring the current revision', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    const source =
      historical(5, nodes(50))

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })

  it('rejects a revision newer than the current workspace', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        historical(6),
      ),
    ).toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })

  it('rejects source from another project', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    source.revision.projectId =
      OTHER_PROJECT_ID

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })

  it('rejects an invalid historical workspace', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    const invalid = historical(
      2,
      [
        {
          id: 'signals',

          parentId: 'missing-parent',

          kind: 'file',

          name: 'signals.py',

          content: 'lookback = 20',
        },
      ],
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        invalid,
      ),
    ).toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })

  it('rejects confirmation against a stale workspace state', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    const expected =
      controller.getSnapshot()

    // Modify the source and then return it to
    // its original contents.

    controller.replaceNodes(
      nodes(100),
    )

    controller.replaceNodes(
      nodes(50),
    )

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).not.toBe(expected)

    expect(
      await controller.restoreRevision(
        expected,
        source,
      ),
    ).toBe(false)

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 3. Successful restoration
// ============================================================

describe('Successful historical workspace restoration', () => {
  it('submits historical source against the current baseline', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(true)

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)

    expect(persistence.save)
      .toHaveBeenCalledWith(
        expect.objectContaining({
          revision:
            expect.objectContaining({
              id: revisionId(5),

              revisionNumber: 5,
            }),
        }),

        nodes(20),
      )
  })

  it('adopts the restored source as a new committed revision', async () => {
    const {
      controller,
      source,
    } = await setup()

    await controller.restoreRevision(
      controller.getSnapshot(),
      source,
    )

    const state =
      controller.getSnapshot()

    expect(state.status)
      .toBe('ready')

    expect(state.baseline?.revision?.id)
      .toBe(revisionId(6))

    expect(
      state.baseline?.revision?.revisionNumber,
    ).toBe(6)

    expect(state.nodes)
      .toEqual(nodes(20))

    expect(state.baseline?.nodes)
      .toEqual(nodes(20))

    expect(state.dirty)
      .toBe(false)

    expect(state.requiresReload)
      .toBe(false)

    expect(state.error)
      .toBeNull()
  })

  it('preserves stable historical node identities', async () => {
    const {
      controller,
      source,
    } = await setup()

    await controller.restoreRevision(
      controller.getSnapshot(),
      source,
    )

    expect(
      controller.getSnapshot().nodes[0].id,
    ).toBe('signals')
  })

  it('does not mutate the selected historical source', async () => {
    const {
      controller,
      source,
    } = await setup()

    const original =
      structuredClone(source)

    await controller.restoreRevision(
      controller.getSnapshot(),
      source,
    )

    expect(source)
      .toEqual(original)

    expect(
      controller.getSnapshot().nodes,
    ).not.toBe(source.nodes)
  })

  it('keeps saved and editable node objects independent', async () => {
    const {
      controller,
      source,
    } = await setup()

    await controller.restoreRevision(
      controller.getSnapshot(),
      source,
    )

    const state =
      controller.getSnapshot()

    expect(state.nodes)
      .not.toBe(state.baseline?.nodes)

    expect(state.nodes[0])
      .not.toBe(state.baseline?.nodes[0])

    controller.replaceNodes(
      nodes(80),
    )

    expect(
      controller.getSnapshot().baseline?.nodes,
    ).toEqual(nodes(20))

    expect(
      controller.getSnapshot().dirty,
    ).toBe(true)
  })

  it('supports restoring an empty historical workspace', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    const source = historical(2, [])

    persistence.save.mockResolvedValueOnce(
      saved(6, []),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual([])

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })
})

// ============================================================
// 4. Identical historical source
// ============================================================

describe('No-op historical restoration', () => {
  it('checks the server even when historical source is identical', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    const source =
      historical(2, nodes(50))

    persistence.save.mockResolvedValueOnce(
      saved(5, nodes(50), false),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(true)

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)

    expect(
      controller.getSnapshot()
        .baseline?.revision?.revisionNumber,
    ).toBe(5)
  })

  it('rejects stale no-op restoration requests', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,

        'WORKSPACE_REVISION_CONFLICT',

        'The server workspace has changed.',
      ),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        historical(2, nodes(50)),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().status,
    ).toBe('conflict')

    expect(
      controller.getSnapshot().requiresReload,
    ).toBe(true)
  })
})

// ============================================================
// 5. Mutation isolation
// ============================================================

describe('Restoration mutation isolation', () => {
  it('preserves current source until the server confirms restoration', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    const pending = deferred<
      Awaited<
        ReturnType<ServerWorkspacePersistence['save']>
      >
    >()

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const operation =
      controller.restoreRevision(
        controller.getSnapshot(),
        source,
      )

    expect(
      controller.getSnapshot().status,
    ).toBe('saving')

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(nodes(50))

    expect(
      controller.getSnapshot()
        .baseline?.revision?.revisionNumber,
    ).toBe(5)

    pending.resolve(
      saved(6, source.nodes),
    )

    expect(await operation)
      .toBe(true)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(nodes(20))
  })

  it('blocks concurrent workspace mutations during restoration', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    const pending = deferred<
      Awaited<
        ReturnType<ServerWorkspacePersistence['save']>
      >
    >()

    persistence.save.mockReturnValueOnce(
      pending.promise,
    )

    const operation =
      controller.restoreRevision(
        controller.getSnapshot(),
        source,
      )

    expect(
      controller.replaceNodes(
        nodes(100),
      ),
    ).toBe(false)

    const updater = vi.fn(
      () => nodes(200),
    )

    expect(
      controller.updateNodes(updater),
    ).toBe(false)

    expect(updater)
      .not.toHaveBeenCalled()

    expect(
      await controller.save(),
    ).toBe(false)

    expect(
      await controller.load(),
    ).toBe(false)

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)

    pending.resolve(
      saved(6, source.nodes),
    )

    expect(await operation)
      .toBe(true)

    // Ordinary editing becomes available again.

    expect(
      controller.replaceNodes(
        nodes(80),
      ),
    ).toBe(true)
  })
})

// ============================================================
// 6. Failed restoration
// ============================================================

describe('Historical restoration failure handling', () => {
  it('preserves the working copy after a revision conflict', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,

        'WORKSPACE_REVISION_CONFLICT',

        'The workspace revision has changed.',
      ),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    const state =
      controller.getSnapshot()

    expect(state.status)
      .toBe('conflict')

    expect(state.requiresReload)
      .toBe(true)

    expect(state.nodes)
      .toEqual(nodes(50))

    expect(
      state.baseline?.revision?.revisionNumber,
    ).toBe(5)

    expect(state.dirty)
      .toBe(false)
  })

  it('preserves the working copy after an uncertain network failure', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    persistence.save.mockRejectedValueOnce(
      new Error('Connection lost'),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    const state =
      controller.getSnapshot()

    expect(state.status)
      .toBe('error')

    expect(state.requiresReload)
      .toBe(true)

    expect(state.nodes)
      .toEqual(nodes(50))

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)
  })

  it('blocks further restoration while reconciliation is required', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    persistence.save.mockRejectedValueOnce(
      new Error('Connection lost'),
    )

    await controller.restoreRevision(
      controller.getSnapshot(),
      source,
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(
      await controller.save(),
    ).toBe(false)

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)
  })

  it('allows another explicit attempt after a correctable rejection', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        400,

        'INVALID_WORKSPACE',

        'Invalid workspace.',
      ),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().status,
    ).toBe('ready')

    expect(
      controller.getSnapshot().requiresReload,
    ).toBe(false)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(nodes(50))

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(true)
  })
})

// ============================================================
// 7. Invalid server confirmation
// ============================================================

describe('Restoration response validation', () => {
  it('rejects an unexpected confirmed revision number', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    persistence.save.mockResolvedValueOnce(
      saved(9, source.nodes),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().requiresReload,
    ).toBe(true)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(nodes(50))
  })

  it('rejects unexpected confirmed source content', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    persistence.save.mockResolvedValueOnce(
      saved(6, nodes(999)),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().requiresReload,
    ).toBe(true)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(nodes(50))
  })

  it('rejects an incorrect no-op result for changed source', async () => {
    const {
      controller,
      source,
      persistence,
    } = await setup()

    persistence.save.mockResolvedValueOnce(
      saved(5, source.nodes, false),
    )

    expect(
      await controller.restoreRevision(
        controller.getSnapshot(),
        source,
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().requiresReload,
    ).toBe(true)
  })
})
import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  IDBFactory,
} from 'fake-indexeddb'

import {
  createServerResearchWorkspace,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerWorkspacePersistence,
} from '../hooks/useServerResearchWorkspace'

import {
  canResolveLiveWorkspaceConflict,
  prepareLiveWorkspaceSession,
} from '../hooks/useLiveWorkspaceReconciliation'

import {
  createWorkspaceReconciliation,
} from '../types/workspaceReconciliation'

import type {
  ReconciliationHistoryReader,
} from '../types/workspaceReconciliation'

import {
  createResearchDraftRepository,
} from '../types/researchDrafts'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ServerWorkspaceSnapshot,
} from '../api/researchWorkspaceAdapter'

import type {
  WorkspaceMergeChoice,
} from '../types/workspaceMerge'

import type {
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Fixtures
// ============================================================

const OWNER = 'player-1'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const TIMESTAMP =
  '2026-12-02T10:00:00.000Z'

function revisionId(
  number: number,
): string {
  return (
    '22222222-2222-4222-8222-'
    + number.toString(16).padStart(12, '0')
  )
}

function nodes(
  lookback = 20,
  risk = 0.01,
): WorkspaceNode[] {
  return [
    {
      id: 'signals',

      name: 'signals.py',

      parentId: null,

      kind: 'file',

      content: `lookback = ${lookback}\n`,
    },

    {
      id: 'risk',

      name: 'risk.py',

      parentId: null,

      kind: 'file',

      content: `max_risk = ${risk}\n`,
    },
  ]
}

function snapshot(
  number: number,
  source = nodes(),
): ServerWorkspaceSnapshot {
  const id = revisionId(number)

  return {
    project: {
      id: PROJECT_ID,

      name: 'Quantitative Research',

      template: 'modular',

      blueprintVersion: '1.0',

      currentRevisionId: id,

      currentRevisionNumber: number,

      version: number + 1,

      createdAtUtc: TIMESTAMP,

      updatedAtUtc: TIMESTAMP,
    },

    revision: {
      id,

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

    nodes: source,
  }
}

function choices(
  entries: Array<
    [string, WorkspaceMergeChoice]
  > = [],
) {
  return new Map(entries)
}

// ============================================================
// 2. Create a genuine controller conflict state
// ============================================================

async function setup(
  remote = snapshot(
    2,
    nodes(20, 0.02),
  ),
) {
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

  persistence.load.mockResolvedValueOnce(
    snapshot(1),
  )

  persistence.load.mockResolvedValue(remote)

  const controller =
    createServerResearchWorkspace(
      PROJECT_ID,
      persistence,
    )

  await controller.load()

  controller.replaceNodes(
    nodes(50),
  )

  persistence.save.mockRejectedValueOnce(
    new ResearchApiError(
      409,

      'WORKSPACE_REVISION_CONFLICT',

      'The server workspace has changed.',
    ),
  )

  expect(
    await controller.save(),
  ).toBe(false)

  expect(
    controller.getSnapshot().status,
  ).toBe('conflict')

  const history = {
    loadRevision:
      vi.fn<
        ReconciliationHistoryReader['loadRevision']
      >(),
  }

  const reconciliation =
    createWorkspaceReconciliation(
      persistence,
      history,
    )

  const repository =
    createResearchDraftRepository(
      new IDBFactory(),

      () => new Date(TIMESTAMP),
    )

  async function prepare(
    signal?: AbortSignal,
  ) {
    return prepareLiveWorkspaceSession(
      OWNER,

      controller,

      signal,

      reconciliation,

      repository,
    )
  }

  return {
    controller,

    persistence,

    history,

    reconciliation,

    repository,

    prepare,
  }
}

// ============================================================
// 3. Availability
// ============================================================

describe('Live reconciliation availability', () => {
  it('is available after an actual controller conflict', async () => {
    const { controller } =
      await setup()

    expect(
      canResolveLiveWorkspaceConflict(
        controller.getSnapshot(),
      ),
    ).toBe(true)
  })

  it('is not available while saving', async () => {
    const { controller } =
      await setup()

    expect(
      canResolveLiveWorkspaceConflict({
        ...controller.getSnapshot(),

        status: 'saving',
      }),
    ).toBe(false)
  })

  it('is not available for a normal ready workspace', async () => {
    const { controller } =
      await setup()

    expect(
      canResolveLiveWorkspaceConflict({
        ...controller.getSnapshot(),

        status: 'ready',

        requiresReload: false,
      }),
    ).toBe(false)
  })
})

// ============================================================
// 4. Live reconciliation preparation
// ============================================================

describe('Live workspace reconciliation preparation', () => {
  it('preserves the original working copy during preparation', async () => {
    const {
      controller,
      prepare,
    } = await setup()

    const original =
      controller.getSnapshot()

    await prepare()

    expect(
      controller.getSnapshot(),
    ).toBe(original)
  })

  it('retrieves the current revision without requesting history', async () => {
    const {
      prepare,
      persistence,
      history,
    } = await setup()

    await prepare()

    expect(persistence.load)
      .toHaveBeenCalledTimes(2)

    expect(history.loadRevision)
      .not.toHaveBeenCalled()
  })

  it('creates an independent backup of the original local source', async () => {
    const {
      prepare,
      repository,
    } = await setup()

    await prepare()

    const drafts =
      await repository.list({
        ownerId: OWNER,

        projectId: PROJECT_ID,
      })

    expect(drafts)
      .toHaveLength(1)

    expect(drafts[0])
      .toMatchObject({
        ownerId: OWNER,

        projectId: PROJECT_ID,

        baseRevisionId: revisionId(1),

        baseRevisionNumber: 1,

        generation: 1,

        nodes: nodes(50),
      })
  })

  it('does not prepare against a non-advancing server revision', async () => {
    const { prepare } =
      await setup(
        snapshot(1),
      )

    await expect(
      prepare(),
    ).rejects.toThrow(
      'did not return a newer workspace revision',
    )
  })

  it('does not prepare when the workspace changes during retrieval', async () => {
    const {
      controller,
      persistence,
      prepare,
    } = await setup()

    persistence.load.mockImplementationOnce(
      async () => {
        controller.replaceNodes(
          nodes(999),
        )

        return snapshot(
          2,
          nodes(20, 0.02),
        )
      },
    )

    await expect(
      prepare(),
    ).rejects.toThrow(
      'working copy changed',
    )
  })
})

// ============================================================
// 5. Applying live reconciliation
// ============================================================

describe('Live workspace reconciliation application', () => {
  it('combines independent changes without leaving the active workspace', async () => {
    const {
      controller,
      prepare,
    } = await setup()

    const session =
      await prepare()

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(true)

    const result =
      controller.getSnapshot()

    expect(result.status)
      .toBe('ready')

    expect(result.requiresReload)
      .toBe(false)

    expect(result.error)
      .toBeNull()

    expect(result.dirty)
      .toBe(true)

    expect(result.nodes)
      .toEqual(
        expect.arrayContaining(
          nodes(50, 0.02),
        ),
      )

    expect(
      result.baseline?.revision?.id,
    ).toBe(revisionId(2))
  })

  it('does not perform a server mutation when applying reconciliation', async () => {
    const {
      prepare,
      persistence,
    } = await setup()

    const session =
      await prepare()

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(true)

    // The only server save was the original
    // request that returned HTTP 409.

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)
  })

  it('publishes the reconciled baseline and source atomically', async () => {
    const {
      controller,
      prepare,
    } = await setup()

    const session =
      await prepare()

    const listener =
      vi.fn()

    const unsubscribe =
      controller.subscribe(listener)

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(true)

    expect(listener)
      .toHaveBeenCalledTimes(1)

    unsubscribe()
  })

  it('does not apply unresolved conflicting source', async () => {
    const {
      controller,
      prepare,
    } = await setup(
      snapshot(
        2,
        nodes(100),
      ),
    )

    const original =
      controller.getSnapshot()

    const session =
      await prepare()

    expect(
      session.plan.resolve().status,
    ).toBe('conflict')

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toBe(original)
  })

  it('accepts an explicit local source decision', async () => {
    const {
      controller,
      prepare,
    } = await setup(
      snapshot(
        2,
        nodes(100, 0.02),
      ),
    )

    const session =
      await prepare()

    expect(
      session.apply(
        choices([
          ['signals', 'local'],
        ]),
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(
      expect.arrayContaining(
        nodes(50, 0.02),
      ),
    )
  })

  it('recognizes a clean workspace when server source is selected', async () => {
    const {
      controller,
      prepare,
    } = await setup(
      snapshot(
        2,
        nodes(100),
      ),
    )

    const session =
      await prepare()

    expect(
      session.apply(
        choices([
          ['signals', 'server'],
        ]),
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(
      expect.arrayContaining(
        nodes(100),
      ),
    )
  })

  it('retains the pre-reconciliation backup after choosing server source', async () => {
    const {
      prepare,
      repository,
    } = await setup(
      snapshot(
        2,
        nodes(100),
      ),
    )

    const session =
      await prepare()

    session.apply(
      choices([
        ['signals', 'server'],
      ]),
    )

    const drafts =
      await repository.list({
        ownerId: OWNER,

        projectId: PROJECT_ID,
      })

    expect(drafts)
      .toHaveLength(1)

    expect(drafts[0].nodes)
      .toEqual(nodes(50))
  })
})

// ============================================================
// 6. Stale plan protection
// ============================================================

describe('Live reconciliation stale session protection', () => {
  it('rejects application after further local editing', async () => {
    const {
      controller,
      prepare,
    } = await setup()

    const session =
      await prepare()

    controller.replaceNodes(
      nodes(999),
    )

    const updated =
      controller.getSnapshot()

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toBe(updated)
  })

  it('does not apply the same session twice', async () => {
    const { prepare } =
      await setup()

    const session =
      await prepare()

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(true)

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(false)
  })

  it('rejects application of a cancelled session', async () => {
    const {
      controller,
      prepare,
    } = await setup()

    const cancellation =
      new AbortController()

    const original =
      controller.getSnapshot()

    const session =
      await prepare(
        cancellation.signal,
      )

    cancellation.abort()

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toBe(original)
  })

  it('does not prepare when already cancelled', async () => {
    const {
      prepare,
      persistence,
    } = await setup()

    const cancellation =
      new AbortController()

    cancellation.abort()

    await expect(
      prepare(
        cancellation.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    // Only the initial workspace load.

    expect(persistence.load)
      .toHaveBeenCalledTimes(1)
  })
})

// ============================================================
// 7. Recovery backup failures
// ============================================================

describe('Live reconciliation backup safety', () => {
  it('does not expose an applicable plan when backup fails', async () => {
    const {
      controller,
      reconciliation,
    } = await setup()

    const original =
      controller.getSnapshot()

    const backup = {
      save: vi.fn().mockRejectedValue(
        new Error(
          'Browser storage quota exceeded.',
        ),
      ),
    }

    await expect(
      prepareLiveWorkspaceSession(
        OWNER,

        controller,

        undefined,

        reconciliation,

        backup,
      ),
    ).rejects.toThrow(
      'original conflicting source could not be backed up',
    )

    expect(
      controller.getSnapshot(),
    ).toBe(original)
  })
})

// ============================================================
// 8. Subsequent authoritative server save
// ============================================================

describe('Saving a live reconciled workspace', () => {
  it('uses the newer revision as the save baseline', async () => {
    const {
      controller,
      persistence,
      prepare,
    } = await setup()

    const session =
      await prepare()

    expect(
      session.apply(
        choices(),
      ),
    ).toBe(true)

    const merged =
      controller.getSnapshot().nodes

    const saved =
      snapshot(
        3,
        merged,
      )

    persistence.save.mockResolvedValueOnce({
      ...saved,

      revision: saved.revision!,

      createdNewRevision: true,
    })

    expect(
      await controller.save(),
    ).toBe(true)

    expect(persistence.save)
      .toHaveBeenLastCalledWith(
        snapshot(
          2,
          nodes(20, 0.02),
        ),

        merged,
      )

    expect(
      controller.getSnapshot()
        .baseline?.revision?.revisionNumber,
    ).toBe(3)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })

  it('retains reconciled source if another server conflict occurs', async () => {
    const {
      controller,
      persistence,
      prepare,
    } = await setup()

    const session =
      await prepare()

    session.apply(
      choices(),
    )

    const merged =
      controller.getSnapshot().nodes

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,

        'WORKSPACE_REVISION_CONFLICT',

        'Another server revision was committed.',
      ),
    )

    expect(
      await controller.save(),
    ).toBe(false)

    expect(
      controller.getSnapshot().status,
    ).toBe('conflict')

    expect(
      controller.getSnapshot().nodes,
    ).toEqual(merged)

    expect(
      canResolveLiveWorkspaceConflict(
        controller.getSnapshot(),
      ),
    ).toBe(true)
  })
})
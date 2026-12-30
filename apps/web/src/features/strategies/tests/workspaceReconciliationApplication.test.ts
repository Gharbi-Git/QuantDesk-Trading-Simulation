import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createServerResearchWorkspace,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerWorkspacePersistence,
} from '../hooks/useServerResearchWorkspace'

import {
  createReconciliationPlan,
} from '../types/workspaceReconciliation'

import type {
  ReconciliationSnapshots,
} from '../types/workspaceReconciliation'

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

const OTHER_PROJECT_ID =
  '99999999-9999-4999-8999-999999999999'

const DRAFT_ID =
  '44444444-4444-4444-8444-444444444444'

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
      parentId: null,
      name: 'signals.py',
      kind: 'file',
      content: `lookback = ${lookback}\n`,
    },
    {
      id: 'risk',
      parentId: null,
      name: 'risk.py',
      kind: 'file',
      content: `max_risk = ${risk}\n`,
    },
  ]
}

function snapshot(
  number: number,
  source = nodes(),
  projectId = PROJECT_ID,
): ServerWorkspaceSnapshot {
  const id = revisionId(number)

  return {
    project: {
      id: projectId,

      name: 'Quantitative Research',

      template: 'modular',

      blueprintVersion: '1.0',

      currentRevisionId: id,

      currentRevisionNumber: number,

      version: number,

      createdAtUtc: TIMESTAMP,

      updatedAtUtc: TIMESTAMP,
    },

    revision: {
      id,

      projectId,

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

function input(
  overrides: Partial<ReconciliationSnapshots> = {},
): ReconciliationSnapshots {
  return {
    ownerId: OWNER,

    projectId: PROJECT_ID,

    source: {
      kind: 'draft',

      draftId: DRAFT_ID,

      generation: 1,
    },

    baseRevisionId: revisionId(1),

    baseRevisionNumber: 1,

    baseNodes: nodes(),

    localNodes: nodes(50),

    server: snapshot(
      2,
      nodes(20, 0.02),
    ),

    ...overrides,
  }
}

function choices(
  entries: Array<
    [string, WorkspaceMergeChoice]
  > = [],
) {
  return new Map(entries)
}

async function setup(
  initial = snapshot(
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

  persistence.load.mockResolvedValue(
    initial,
  )

  const controller =
    createServerResearchWorkspace(
      PROJECT_ID,
      persistence,
    )

  await controller.load()

  return {
    controller,
    persistence,
  }
}

// ============================================================
// 2. Successful reconciliation application
// ============================================================

describe('Workspace reconciliation application', () => {
  it('applies a compatible merged working copy', async () => {
    const { controller } =
      await setup()

    const plan =
      createReconciliationPlan(
        input(),
      )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),
        plan,
        choices(),
      ),
    ).toBe(true)

    const state =
      controller.getSnapshot()

    expect(state.status)
      .toBe('ready')

    expect(state.dirty)
      .toBe(true)

    expect(state.nodes)
      .toEqual(
        expect.arrayContaining(
          nodes(50, 0.02),
        ),
      )

    expect(
      state.baseline?.revision?.id,
    ).toBe(revisionId(2))
  })

  it('advances the active baseline when preparation observes a newer revision', async () => {
    const { controller } =
      await setup(
        snapshot(1),
      )

    const expected =
      controller.getSnapshot()

    const plan =
      createReconciliationPlan(
        input(),
      )

    expect(
      controller.applyDraftReconciliation(
        expected,
        plan,
        choices(),
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot().baseline,
    ).toEqual(
      snapshot(
        2,
        nodes(20, 0.02),
      ),
    )
  })

  it('does not automatically save merged source to the server', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    controller.applyDraftReconciliation(
      controller.getSnapshot(),

      createReconciliationPlan(
        input(),
      ),

      choices(),
    )

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })

  it('publishes the working copy and baseline in one transition', async () => {
    const { controller } =
      await setup(
        snapshot(1),
      )

    const listener = vi.fn()

    const unsubscribe =
      controller.subscribe(listener)

    controller.applyDraftReconciliation(
      controller.getSnapshot(),

      createReconciliationPlan(
        input(),
      ),

      choices(),
    )

    expect(listener)
      .toHaveBeenCalledTimes(1)

    unsubscribe()
  })

  it('keeps independent source objects for the baseline and working copy', async () => {
    const { controller } =
      await setup()

    controller.applyDraftReconciliation(
      controller.getSnapshot(),

      createReconciliationPlan(
        input(),
      ),

      choices(),
    )

    const state =
      controller.getSnapshot()

    expect(state.nodes)
      .not.toBe(
        state.baseline?.nodes,
      )

    for (const node of state.nodes) {
      expect(node)
        .not.toBe(
          state.baseline?.nodes.find(
            (saved) => saved.id === node.id,
          ),
        )
    }
  })

  it('recognizes a clean result after selecting server source', async () => {
    const current =
      snapshot(
        2,
        nodes(100),
      )

    const { controller } =
      await setup(current)

    const plan =
      createReconciliationPlan(
        input({
          server: current,
        }),
      )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),

        plan,

        choices([
          ['signals', 'server'],
        ]),
      ),
    ).toBe(true)

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)
  })
})

// ============================================================
// 3. Conflict safety
// ============================================================

describe('Workspace reconciliation conflict safety', () => {
  it('does not apply unresolved node conflicts', async () => {
    const current =
      snapshot(
        2,
        nodes(100),
      )

    const { controller } =
      await setup(current)

    const expected =
      controller.getSnapshot()

    const plan =
      createReconciliationPlan(
        input({
          server: current,
        }),
      )

    expect(
      controller.applyDraftReconciliation(
        expected,
        plan,
        choices(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toBe(expected)
  })

  it('applies an explicitly resolved node conflict', async () => {
    const current =
      snapshot(
        2,
        nodes(100, 0.02),
      )

    const { controller } =
      await setup(current)

    const plan =
      createReconciliationPlan(
        input({
          server: current,
        }),
      )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),

        plan,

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

  it('does not apply unresolved structural conflicts', async () => {
    const local: WorkspaceNode[] = [
      {
        id: 'local-file',

        name: 'main.py',

        parentId: null,

        kind: 'file',

        content: 'x = 1\n',
      },
    ]

    const remote: WorkspaceNode[] = [
      {
        id: 'server-file',

        name: 'main.py',

        parentId: null,

        kind: 'file',

        content: 'x = 2\n',
      },
    ]

    const current =
      snapshot(2, remote)

    const { controller } =
      await setup(current)

    const expected =
      controller.getSnapshot()

    const plan =
      createReconciliationPlan(
        input({
          baseNodes: [],

          localNodes: local,

          server: current,
        }),
      )

    expect(
      controller.applyDraftReconciliation(
        expected,
        plan,
        choices(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toBe(expected)
  })
})

// ============================================================
// 4. Stale prepared plans
// ============================================================

describe('Stale reconciliation protection', () => {
  it('rejects a plan when the working copy changed after preparation', async () => {
    const { controller } =
      await setup()

    const expected =
      controller.getSnapshot()

    const plan =
      createReconciliationPlan(
        input(),
      )

    controller.replaceNodes(
      nodes(999, 0.02),
    )

    const edited =
      controller.getSnapshot()

    expect(
      controller.applyDraftReconciliation(
        expected,
        plan,
        choices(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toBe(edited)
  })

  it('rejects a plan even if intermediate edits were reverted', async () => {
    const { controller } =
      await setup()

    const expected =
      controller.getSnapshot()

    const plan =
      createReconciliationPlan(
        input(),
      )

    controller.replaceNodes(
      nodes(999, 0.02),
    )

    controller.replaceNodes(
      nodes(20, 0.02),
    )

    expect(
      controller.getSnapshot().dirty,
    ).toBe(false)

    expect(
      controller.applyDraftReconciliation(
        expected,
        plan,
        choices(),
      ),
    ).toBe(false)
  })

  it('does not replace an already dirty working copy', async () => {
    const { controller } =
      await setup()

    controller.replaceNodes(
      nodes(999, 0.02),
    )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),

        createReconciliationPlan(
          input(),
        ),

        choices(),
      ),
    ).toBe(false)
  })

  it('rejects a plan after another workspace load', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    const expected =
      controller.getSnapshot()

    const plan =
      createReconciliationPlan(
        input(),
      )

    persistence.load.mockResolvedValueOnce(
      snapshot(
        3,
        nodes(100, 0.03),
      ),
    )

    await controller.load()

    expect(
      controller.applyDraftReconciliation(
        expected,
        plan,
        choices(),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot()
        .baseline?.revision?.revisionNumber,
    ).toBe(3)
  })

  it('rejects an older proposed server baseline', async () => {
    const { controller } =
      await setup(
        snapshot(3),
      )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),

        createReconciliationPlan(
          input(),
        ),

        choices(),
      ),
    ).toBe(false)
  })

  it('rejects inconsistent contents for the same server revision', async () => {
    const { controller } =
      await setup()

    const plan =
      createReconciliationPlan(
        input({
          server: snapshot(
            2,
            nodes(999),
          ),
        }),
      )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),

        plan,

        choices([
          ['signals', 'local'],
        ]),
      ),
    ).toBe(false)
  })
})

// ============================================================
// 5. Source and project isolation
// ============================================================

describe('Reconciliation application isolation', () => {
  it('rejects a reconciliation for another project', async () => {
    const { controller } =
      await setup()

    const plan =
      createReconciliationPlan(
        input({
          projectId: OTHER_PROJECT_ID,

          server: snapshot(
            2,
            nodes(20, 0.02),
            OTHER_PROJECT_ID,
          ),
        }),
      )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),
        plan,
        choices(),
      ),
    ).toBe(false)
  })

  it('does not accept a live conflict plan through the draft-only operation', async () => {
    const { controller } =
      await setup()

    const plan =
      createReconciliationPlan(
        input({
          source: {
            kind: 'live-conflict',
          },
        }),
      )

    expect(
      controller.applyDraftReconciliation(
        controller.getSnapshot(),
        plan,
        choices(),
      ),
    ).toBe(false)
  })
})

// ============================================================
// 6. Subsequent server persistence
// ============================================================

describe('Saving a reconciled workspace', () => {
  it('saves against the reconciled server revision', async () => {
    const {
      controller,
      persistence,
    } = await setup()

    controller.applyDraftReconciliation(
      controller.getSnapshot(),

      createReconciliationPlan(
        input(),
      ),

      choices(),
    )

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
      .toHaveBeenCalledWith(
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
})
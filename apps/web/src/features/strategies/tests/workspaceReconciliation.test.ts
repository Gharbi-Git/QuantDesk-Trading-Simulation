import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createWorkspaceReconciliation,
  createReconciliationPlan,
} from '../types/workspaceReconciliation'

import {
  createResearchWorkspaceHistory,
  decodeHistoricalWorkspace,
} from '../api/researchWorkspaceHistory'

import type {
  WorkspaceHistoryTransport,
} from '../api/researchWorkspaceHistory'

import {
  encodeServerWorkspaceNodes,
} from '../api/researchWorkspaceAdapter'

import type {
  ServerWorkspaceSnapshot,
} from '../api/researchWorkspaceAdapter'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ResearchDraft,
} from '../types/researchDrafts'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import type {
  WorkspaceNode,
} from '../types/workspace'

import type {
  WorkspaceMergeChoice,
} from '../types/workspaceMerge'

// ============================================================
// 1. Fixtures
// ============================================================

const OWNER = 'player-1'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const BASE_ID =
  '22222222-2222-4222-8222-222222222222'

const CURRENT_ID =
  '33333333-3333-4333-8333-333333333333'

const DRAFT_ID =
  '44444444-4444-4444-8444-444444444444'

const OTHER_ID =
  '55555555-5555-4555-8555-555555555555'

const TIMESTAMP =
  '2026-12-02T10:00:00.000Z'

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
  number = 1,

  source = nodes(),
): ServerWorkspaceSnapshot {
  const id =
    number === 0
      ? null
      : number === 1
        ? BASE_ID
        : CURRENT_ID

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

    revision:
      id === null
        ? null
        : {
            id,

            projectId: PROJECT_ID,

            revisionNumber: number,

            formatVersion: '1.0',

            archiveDigest:
              `sha256:${'a'.repeat(64)}`,

            compressedSizeBytes: 500,

            uncompressedSizeBytes: 1000,

            entryCount: 3,

            createdAtUtc: TIMESTAMP,
          },

    nodes:
      number === 0
        ? []
        : source,
  }
}

function historicalResponse() {
  const original = snapshot()

  if (!original.revision) {
    throw new Error(
      'The fixture requires a revision.',
    )
  }

  return {
    revision: original.revision,

    workspace: {
      nodes: encodeServerWorkspaceNodes(
        original.nodes,
      ),
    },
  }
}

function draft(
  overrides: Partial<ResearchDraft> = {},
): ResearchDraft {
  return {
    schemaVersion: 1,

    ownerId: OWNER,

    projectId: PROJECT_ID,

    draftId: DRAFT_ID,

    generation: 3,

    updatedAtUtc: TIMESTAMP,

    baseRevisionId: BASE_ID,

    baseRevisionNumber: 1,

    nodes: nodes(50),

    ...overrides,
  }
}

function liveConflict(
  overrides: Partial<ServerWorkspaceState> = {},
): ServerWorkspaceState {
  return {
    projectId: PROJECT_ID,

    status: 'conflict',

    baseline: snapshot(),

    nodes: nodes(50),

    dirty: true,

    requiresReload: true,

    error: {
      status: 409,

      code: 'WORKSPACE_REVISION_CONFLICT',

      message: 'The server workspace has changed.',
    },

    ...overrides,
  }
}

function setup() {
  const api = {
    getRevision:
      vi.fn<
        WorkspaceHistoryTransport['getRevision']
      >(),
  }

  api.getRevision.mockResolvedValue(
    historicalResponse(),
  )

  const history =
    createResearchWorkspaceHistory(api)

  const workspace = {
    load: vi.fn(
      async (
        _projectId: string,
        _signal?: AbortSignal,
      ): Promise<ServerWorkspaceSnapshot> =>
        snapshot(
          2,
          nodes(20, 0.02),
        ),
    ),
  }

  const reconciliation =
    createWorkspaceReconciliation(
      workspace,
      history,
    )

  return {
    api,

    history,

    workspace,

    reconciliation,
  }
}

// ============================================================
// 2. Historical revision validation
// ============================================================

describe('Historical workspace decoding', () => {
  it('decodes an immutable historical workspace', () => {
    const result =
      decodeHistoricalWorkspace(
        historicalResponse(),
        PROJECT_ID,
        BASE_ID,
      )

    expect(result.revision.id)
      .toBe(BASE_ID)

    expect(result.nodes)
      .toEqual(nodes())
  })

  it('rejects historical source from another project', () => {
    const response =
      historicalResponse()

    expect(() =>
      decodeHistoricalWorkspace(
        {
          ...response,

          revision: {
            ...response.revision,

            projectId: OTHER_ID,
          },
        },

        PROJECT_ID,
        BASE_ID,
      ),
    ).toThrow(
      'belongs to another project',
    )
  })

  it('rejects a different revision identifier', () => {
    const response =
      historicalResponse()

    expect(() =>
      decodeHistoricalWorkspace(
        {
          ...response,

          revision: {
            ...response.revision,

            id: CURRENT_ID,
          },
        },

        PROJECT_ID,
        BASE_ID,
      ),
    ).toThrow(
      'different historical revision',
    )
  })

  it('rejects missing workspace content', () => {
    expect(() =>
      decodeHistoricalWorkspace(
        {
          revision:
            historicalResponse().revision,
        },

        PROJECT_ID,
        BASE_ID,
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects invalid source hierarchies', () => {
    expect(() =>
      decodeHistoricalWorkspace(
        {
          ...historicalResponse(),

          workspace: {
            nodes: [
              {
                id: 'orphan',

                parentId: 'missing',

                name: 'main.py',

                kind: 'file',

                content: '',
              },
            ],
          },
        },

        PROJECT_ID,
        BASE_ID,
      ),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 3. Historical HTTP adapter
// ============================================================

describe('Historical workspace retrieval', () => {
  it('requests the exact historical revision', async () => {
    const {
      history,
      api,
    } = setup()

    const signal =
      new AbortController().signal

    await history.loadRevision(
      PROJECT_ID,
      BASE_ID,
      signal,
    )

    expect(api.getRevision)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        BASE_ID,
        signal,
      )
  })

  it('does not request invalid identifiers', async () => {
    const {
      history,
      api,
    } = setup()

    await expect(
      history.loadRevision(
        PROJECT_ID,
        'invalid',
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_HISTORY_REQUEST',
    })

    expect(api.getRevision)
      .not.toHaveBeenCalled()
  })

  it('preserves historical revision not-found errors', async () => {
    const {
      history,
      api,
    } = setup()

    const error =
      new ResearchApiError(
        404,

        'WORKSPACE_REVISION_NOT_FOUND',

        'Revision not found.',
      )

    api.getRevision.mockRejectedValueOnce(
      error,
    )

    await expect(
      history.loadRevision(
        PROJECT_ID,
        BASE_ID,
      ),
    ).rejects.toBe(error)
  })

  it('does not retrieve an already cancelled revision', async () => {
    const {
      history,
      api,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      history.loadRevision(
        PROJECT_ID,
        BASE_ID,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.getRevision)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 4. Draft reconciliation preparation
// ============================================================

describe('Recovery draft reconciliation', () => {
  it('retrieves the base and current server snapshots', async () => {
    const {
      reconciliation,
      workspace,
      api,
    } = setup()

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    expect(workspace.load)
      .toHaveBeenCalledTimes(1)

    expect(api.getRevision)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        BASE_ID,
        undefined,
      )

    expect(
      plan.getSnapshots(),
    ).toMatchObject({
      ownerId: OWNER,

      projectId: PROJECT_ID,

      baseRevisionId: BASE_ID,

      baseRevisionNumber: 1,

      baseNodes: nodes(),

      localNodes: nodes(50),

      source: {
        kind: 'draft',

        draftId: DRAFT_ID,

        generation: 3,
      },
    })
  })

  it('combines independent local and server changes', async () => {
    const { reconciliation } = setup()

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    const result = plan.resolve()

    expect(result.status)
      .toBe('ready')

    if (result.status === 'ready') {
      expect(result.nodes)
        .toEqual(
          expect.arrayContaining(
            nodes(50, 0.02),
          ),
        )

      expect(result.nodes)
        .toHaveLength(2)

      expect(result.baseline.revision?.id)
        .toBe(CURRENT_ID)

      expect(result.dirty)
        .toBe(true)
    }
  })

  it('avoids historical retrieval when the base remains current', async () => {
    const {
      reconciliation,
      workspace,
      api,
    } = setup()

    workspace.load.mockResolvedValueOnce(
      snapshot(),
    )

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    expect(plan.resolve().status)
      .toBe('ready')

    expect(api.getRevision)
      .not.toHaveBeenCalled()
  })

  it('supports drafts captured before the first server revision', async () => {
    const {
      reconciliation,
      workspace,
      api,
    } = setup()

    workspace.load.mockResolvedValueOnce(
      snapshot(0),
    )

    const plan =
      await reconciliation.prepareDraft(
        OWNER,

        draft({
          baseRevisionId: null,

          baseRevisionNumber: 0,
        }),
      )

    expect(
      plan.getSnapshots().baseNodes,
    ).toEqual([])

    expect(plan.resolve().status)
      .toBe('ready')

    expect(api.getRevision)
      .not.toHaveBeenCalled()
  })

  it('rejects a draft belonging to another account', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    await expect(
      reconciliation.prepareDraft(
        OWNER,

        draft({
          ownerId: 'player-2',
        }),
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_RECONCILIATION',
    })

    expect(workspace.load)
      .not.toHaveBeenCalled()
  })

  it('rejects a historical revision number mismatch', async () => {
    const {
      reconciliation,
      api,
    } = setup()

    const response =
      historicalResponse()

    api.getRevision.mockResolvedValueOnce({
      ...response,

      revision: {
        ...response.revision,

        revisionNumber: 2,
      },
    })

    await expect(
      reconciliation.prepareDraft(
        OWNER,
        draft(),
      ),
    ).rejects.toThrow(
      'does not match the draft base',
    )
  })

  it('rejects a base revision newer than the current server revision', async () => {
    const {
      reconciliation,
      api,
    } = setup()

    await expect(
      reconciliation.prepareDraft(
        OWNER,

        draft({
          baseRevisionNumber: 5,
        }),
      ),
    ).rejects.toThrow(
      'newer than the current server revision',
    )

    expect(api.getRevision)
      .not.toHaveBeenCalled()
  })

  it('does not substitute current source for a missing historical revision', async () => {
    const {
      reconciliation,
      api,
    } = setup()

    api.getRevision.mockRejectedValueOnce(
      new ResearchApiError(
        404,

        'WORKSPACE_REVISION_NOT_FOUND',

        'Revision not found.',
      ),
    )

    await expect(
      reconciliation.prepareDraft(
        OWNER,
        draft(),
      ),
    ).rejects.toMatchObject({
      code: 'WORKSPACE_REVISION_NOT_FOUND',
    })
  })

  it('captures local draft contents before awaiting HTTP', async () => {
    const { reconciliation } = setup()

    const original = draft()

    const preparing =
      reconciliation.prepareDraft(
        OWNER,
        original,
      )

    original.nodes[0].name =
      'changed.py'

    const plan = await preparing

    expect(
      plan.getSnapshots().localNodes[0].name,
    ).toBe('signals.py')
  })
})

// ============================================================
// 5. Explicit merge choices
// ============================================================

describe('Reconciliation conflict decisions', () => {
  it('blocks divergent changes to the same source file', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    workspace.load.mockResolvedValueOnce(
      snapshot(
        2,
        nodes(100),
      ),
    )

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    expect(
      plan.resolve(),
    ).toMatchObject({
      status: 'conflict',

      nodeConflicts: [
        {
          nodeId: 'signals',

          kind: 'concurrent-modify',
        },
      ],
    })
  })

  it('applies an explicit local choice without losing unrelated server edits', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    workspace.load.mockResolvedValueOnce(
      snapshot(
        2,
        nodes(100, 0.02),
      ),
    )

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    const result = plan.resolve(
      new Map<string, WorkspaceMergeChoice>([
        ['signals', 'local'],
      ]),
    )

    expect(result.status)
      .toBe('ready')

    if (result.status === 'ready') {
      expect(result.nodes)
        .toEqual(
          expect.arrayContaining(
            nodes(50, 0.02),
          ),
        )

      expect(result.dirty)
        .toBe(true)
    }
  })

  it('recognizes a clean result when the user selects the server source', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    workspace.load.mockResolvedValueOnce(
      snapshot(
        2,
        nodes(100),
      ),
    )

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    const result = plan.resolve(
      new Map<string, WorkspaceMergeChoice>([
        ['signals', 'server'],
      ]),
    )

    expect(result.status)
      .toBe('ready')

    if (result.status === 'ready') {
      expect(result.dirty)
        .toBe(false)

      expect(result.nodes)
        .toEqual(
          expect.arrayContaining(
            nodes(100),
          ),
        )
    }
  })

  it('allows decisions to be changed without modifying the original plan', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    workspace.load.mockResolvedValueOnce(
      snapshot(
        2,
        nodes(100),
      ),
    )

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    const local = plan.resolve(
      new Map<string, WorkspaceMergeChoice>([
        ['signals', 'local'],
      ]),
    )

    const server = plan.resolve(
      new Map<string, WorkspaceMergeChoice>([
        ['signals', 'server'],
      ]),
    )

    expect(local)
      .not.toEqual(server)

    expect(plan.resolve().status)
      .toBe('conflict')
  })
})

// ============================================================
// 6. Live conflict reconciliation
// ============================================================

describe('Live workspace reconciliation', () => {
  it('uses the existing saved baseline without another historical request', async () => {
    const {
      reconciliation,
      api,
    } = setup()

    const plan =
      await reconciliation.prepareLiveConflict(
        OWNER,
        liveConflict(),
      )

    expect(api.getRevision)
      .not.toHaveBeenCalled()

    expect(
      plan.getSnapshots().source,
    ).toEqual({
      kind: 'live-conflict',
    })

    expect(plan.resolve().status)
      .toBe('ready')
  })

  it('preserves the active working copy during preparation', async () => {
    const { reconciliation } = setup()

    const state = liveConflict()

    const original =
      JSON.stringify(state)

    await reconciliation.prepareLiveConflict(
      OWNER,
      state,
    )

    expect(
      JSON.stringify(state),
    ).toBe(original)
  })

  it('requires an unresolved conflict state', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    await expect(
      reconciliation.prepareLiveConflict(
        OWNER,

        liveConflict({
          status: 'ready',

          requiresReload: false,
        }),
      ),
    ).rejects.toThrow(
      'unresolved workspace revision conflict',
    )

    expect(workspace.load)
      .not.toHaveBeenCalled()
  })

  it('does not start reconciliation during a pending mutation', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    await expect(
      reconciliation.prepareLiveConflict(
        OWNER,

        liveConflict({
          status: 'saving',
        }),
      ),
    ).rejects.toThrow()

    expect(workspace.load)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 7. Snapshot isolation
// ============================================================

describe('Reconciliation snapshot isolation', () => {
  it('does not expose mutable internal source snapshots', async () => {
    const { reconciliation } = setup()

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    const exposed =
      plan.getSnapshots()

    exposed.localNodes[0].name =
      'modified.py'

    exposed.server.project.name =
      'modified project'

    expect(
      plan.getSnapshots().localNodes[0].name,
    ).toBe('signals.py')

    expect(
      plan.getSnapshots().server.project.name,
    ).toBe('Quantitative Research')
  })

  it('does not expose mutable internal merge results', async () => {
    const { reconciliation } = setup()

    const plan =
      await reconciliation.prepareDraft(
        OWNER,
        draft(),
      )

    const first = plan.resolve()

    if (first.status !== 'ready') {
      throw new Error(
        'Expected a ready merge.',
      )
    }

    first.nodes[0].name =
      'modified.py'

    const second = plan.resolve()

    expect(second.status)
      .toBe('ready')

    if (second.status === 'ready') {
      expect(
        second.nodes.some(
          (node) =>
            node.name === 'modified.py',
        ),
      ).toBe(false)
    }
  })

  it('rejects different source for the same immutable revision', () => {
    expect(() =>
      createReconciliationPlan({
        ownerId: OWNER,

        projectId: PROJECT_ID,

        source: {
          kind: 'live-conflict',
        },

        baseRevisionId: BASE_ID,

        baseRevisionNumber: 1,

        baseNodes: nodes(999),

        localNodes: nodes(50),

        server: snapshot(),
      }),
    ).toThrow(
      'same immutable revision',
    )
  })
})

// ============================================================
// 8. Cancellation and server failures
// ============================================================

describe('Reconciliation request safety', () => {
  it('does not start an already cancelled preparation', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      reconciliation.prepareDraft(
        OWNER,
        draft(),
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(workspace.load)
      .not.toHaveBeenCalled()
  })

  it('does not request history after a cancelled workspace load', async () => {
    const {
      reconciliation,
      workspace,
      api,
    } = setup()

    const controller =
      new AbortController()

    workspace.load.mockImplementationOnce(
      async () => {
        controller.abort()

        return snapshot(2)
      },
    )

    await expect(
      reconciliation.prepareDraft(
        OWNER,
        draft(),
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.getRevision)
      .not.toHaveBeenCalled()
  })

  it('preserves backend authorization errors', async () => {
    const {
      reconciliation,
      workspace,
    } = setup()

    const error =
      new ResearchApiError(
        403,

        'FORBIDDEN',

        'Access denied.',
      )

    workspace.load.mockRejectedValueOnce(
      error,
    )

    await expect(
      reconciliation.prepareDraft(
        OWNER,
        draft(),
      ),
    ).rejects.toBe(error)
  })
})
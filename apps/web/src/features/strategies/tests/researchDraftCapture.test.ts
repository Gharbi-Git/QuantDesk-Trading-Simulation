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
  classifyResearchDraft,
  createDraftContent,
  createResearchDraftCapture,
} from '../hooks/researchDraftCapture'

import {
  createResearchDraftRepository,
} from '../types/researchDrafts'

import type {
  ResearchDraft,
  ResearchDraftIdentity,
} from '../types/researchDrafts'

import type {
  ServerWorkspaceSnapshot,
} from '../api/researchWorkspaceAdapter'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import type {
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Fixtures
// ============================================================

const OWNER = 'player-1'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const NEXT_REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

const DRAFT_ID =
  '44444444-4444-4444-8444-444444444444'

const OTHER_DRAFT_ID =
  '55555555-5555-4555-8555-555555555555'

const TIMESTAMP =
  '2026-12-02T10:00:00.000Z'

const ORIGINAL = 'lookback = 20\n'

const EDITED = 'lookback = 50\n'

const FURTHER_EDIT = 'lookback = 100\n'

function identity(
  overrides: Partial<ResearchDraftIdentity> = {},
): ResearchDraftIdentity {
  return {
    ownerId: OWNER,
    projectId: PROJECT_ID,
    draftId: DRAFT_ID,
    ...overrides,
  }
}

function nodes(
  content = ORIGINAL,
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

function baseline(
  number = 1,
  content = ORIGINAL,
): ServerWorkspaceSnapshot {
  const id =
    number === 0
      ? null
      : number === 1
        ? REVISION_ID
        : NEXT_REVISION_ID

  return {
    project: {
      id: PROJECT_ID,

      name: 'Quantitative Research',

      template: 'modular',

      blueprintVersion: '1.0',

      currentRevisionId: id,

      currentRevisionNumber: number,

      version: number,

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
        : nodes(content),
  }
}

function workspace(
  content = ORIGINAL,
  overrides: Partial<ServerWorkspaceState> = {},
): ServerWorkspaceState {
  return {
    projectId: PROJECT_ID,

    status: 'ready',

    baseline: baseline(),

    nodes: nodes(content),

    dirty: content !== ORIGINAL,

    error: null,

    requiresReload: false,

    ...overrides,
  }
}

function draft(
  overrides: Partial<ResearchDraft> = {},
): ResearchDraft {
  return {
    schemaVersion: 1,

    ...identity(),

    baseRevisionId: REVISION_ID,

    baseRevisionNumber: 1,

    nodes: nodes(EDITED),

    generation: 1,

    updatedAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function deferred() {
  let resolve!: () => void

  const promise = new Promise<void>(
    (resolvePromise) => {
      resolve = resolvePromise
    },
  )

  return {
    promise,
    resolve,
  }
}

function setup() {
  const factory = new IDBFactory()

  const repository =
    createResearchDraftRepository(
      factory,
      () => new Date(TIMESTAMP),
    )

  const transport = {
    save: vi.fn(repository.save),

    remove: vi.fn(repository.remove),
  }

  const capture =
    createResearchDraftCapture(
      identity(),
      transport,
    )

  return {
    factory,
    repository,
    transport,
    capture,
  }
}

// ============================================================
// 2. Recovery compatibility
// ============================================================

describe('Research draft compatibility', () => {
  it('accepts a draft based on the current revision', () => {
    expect(
      classifyResearchDraft(
        draft(),
        baseline(),
      ),
    ).toBe('compatible')
  })

  it('rejects automatic recovery against a newer revision', () => {
    expect(
      classifyResearchDraft(
        draft(),
        baseline(
          2,
          FURTHER_EDIT,
        ),
      ),
    ).toBe('stale')
  })

  it('recognizes source already committed to the server', () => {
    expect(
      classifyResearchDraft(
        draft(),
        baseline(2, EDITED),
      ),
    ).toBe('already-saved')
  })

  it('recognizes unchanged source', () => {
    expect(
      classifyResearchDraft(
        draft({
          nodes: nodes(),
        }),

        baseline(),
      ),
    ).toBe('already-saved')
  })

  it('rejects a mismatched revision number', () => {
    expect(
      classifyResearchDraft(
        draft({
          baseRevisionNumber: 2,
        }),

        baseline(),
      ),
    ).toBe('stale')
  })

  it('supports recovery before an initial revision exists', () => {
    expect(
      classifyResearchDraft(
        draft({
          baseRevisionId: null,

          baseRevisionNumber: 0,
        }),

        baseline(0),
      ),
    ).toBe('compatible')
  })

  it('does not treat another project as compatible', () => {
    expect(
      classifyResearchDraft(
        draft({
          projectId: OTHER_DRAFT_ID,
        }),

        baseline(),
      ),
    ).toBe('stale')
  })
})

// ============================================================
// 3. Capture policy
// ============================================================

describe('Research draft capture policy', () => {
  it('does not create a draft for a clean workspace', () => {
    expect(
      createDraftContent(
        workspace(),
      ),
    ).toBeNull()
  })

  it('captures dirty source and its base revision', () => {
    expect(
      createDraftContent(
        workspace(EDITED),
      ),
    ).toEqual({
      baseRevisionId: REVISION_ID,

      baseRevisionNumber: 1,

      nodes: nodes(EDITED),
    })
  })

  it('does not capture before server loading completes', () => {
    expect(
      createDraftContent(
        workspace(EDITED, {
          baseline: null,
        }),
      ),
    ).toBeNull()
  })

  it('captures source while a server save is pending', () => {
    expect(
      createDraftContent(
        workspace(ORIGINAL, {
          status: 'saving',
          dirty: false,
        }),
      ),
    ).not.toBeNull()
  })

  it('retains source after an uncertain server outcome', () => {
    expect(
      createDraftContent(
        workspace(ORIGINAL, {
          status: 'error',
          requiresReload: true,
        }),
      ),
    ).not.toBeNull()
  })

  it('captures independent source nodes', () => {
    const current =
      workspace(EDITED)

    const captured =
      createDraftContent(current)

    current.nodes[0].name = 'modified'

    expect(
      captured?.nodes[0].name,
    ).toBe('src')
  })
})

// ============================================================
// 4. Basic recovery capture
// ============================================================

describe('Automatic research draft persistence', () => {
  it('does not write a clean workspace', async () => {
    const {
      capture,
      transport,
    } = setup()

    capture.observe(
      workspace(),
    )

    await capture.flush()

    expect(transport.save)
      .not.toHaveBeenCalled()
  })

  it('captures an edited workspace automatically', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await expect(
      capture.flush(),
    ).resolves.toBe(true)

    expect(
      capture.getSnapshot(),
    ).toMatchObject({
      status: 'stored',

      generation: 1,

      error: null,
    })

    const stored =
      await repository.get(
        identity(),
      )

    expect(stored?.nodes)
      .toEqual(nodes(EDITED))
  })

  it('increments generation when source changes', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    capture.observe(
      workspace(FURTHER_EDIT),
    )

    await capture.flush()

    const stored =
      await repository.get(
        identity(),
      )

    expect(stored?.generation)
      .toBe(2)

    expect(stored?.nodes)
      .toEqual(nodes(FURTHER_EDIT))
  })

  it('does not rewrite identical source snapshots', async () => {
    const {
      capture,
      transport,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    expect(transport.save)
      .toHaveBeenCalledTimes(1)
  })

  it('ignores snapshots belonging to another project', async () => {
    const {
      capture,
      transport,
    } = setup()

    capture.observe(
      workspace(EDITED, {
        projectId: OTHER_DRAFT_ID,
      }),
    )

    await capture.flush()

    expect(transport.save)
      .not.toHaveBeenCalled()
  })

  it('does not delete a draft when loading begins', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    capture.observe(
      workspace(ORIGINAL, {
        status: 'loading',
      }),
    )

    await capture.flush()

    expect(
      await repository.get(
        identity(),
      ),
    ).not.toBeNull()
  })
})

// ============================================================
// 5. Serialized draft operations
// ============================================================

describe('Research draft write serialization', () => {
  it('coalesces waiting changes into the latest source', async () => {
    const {
      capture,
      repository,
      transport,
    } = setup()

    const gate = deferred()

    transport.save.mockImplementationOnce(
      async (...args) => {
        await gate.promise

        return repository.save(...args)
      },
    )

    capture.observe(
      workspace(EDITED),
    )

    // Allow the first transaction to begin.
    await Promise.resolve()

    expect(transport.save)
      .toHaveBeenCalledTimes(1)

    capture.observe(
      workspace(FURTHER_EDIT),
    )

    capture.observe(
      workspace('lookback = 200\n'),
    )

    expect(transport.save)
      .toHaveBeenCalledTimes(1)

    gate.resolve()

    await capture.flush()

    expect(transport.save)
      .toHaveBeenCalledTimes(2)

    const stored =
      await repository.get(
        identity(),
      )

    expect(stored?.generation)
      .toBe(2)

    expect(stored?.nodes)
      .toEqual(
        nodes('lookback = 200\n'),
      )
  })

  it('removes a draft when the source becomes clean during a pending write', async () => {
    const {
      capture,
      repository,
      transport,
    } = setup()

    const gate = deferred()

    transport.save.mockImplementationOnce(
      async (...args) => {
        await gate.promise

        return repository.save(...args)
      },
    )

    capture.observe(
      workspace(EDITED),
    )

    await Promise.resolve()

    capture.observe(
      workspace(),
    )

    gate.resolve()

    await capture.flush()

    expect(
      await repository.get(
        identity(),
      ),
    ).toBeNull()

    expect(
      capture.getSnapshot().status,
    ).toBe('idle')
  })
})

// ============================================================
// 6. Server save coordination
// ============================================================

describe('Research draft server save coordination', () => {
  it('removes the draft after a confirmed server save', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    capture.observe(
      workspace(EDITED, {
        baseline: baseline(2, EDITED),

        dirty: false,
      }),
    )

    await capture.flush()

    expect(
      await repository.get(
        identity(),
      ),
    ).toBeNull()
  })

  it('removes the draft when unsaved edits are reverted', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    capture.observe(
      workspace(),
    )

    await capture.flush()

    expect(
      await repository.get(
        identity(),
      ),
    ).toBeNull()
  })

  it('advances draft provenance when further edits remain', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    // Additional edits remain after revision #2
    // has been successfully committed.
    capture.observe(
      workspace(FURTHER_EDIT, {
        baseline: baseline(2, EDITED),

        dirty: true,
      }),
    )

    await capture.flush()

    const stored =
      await repository.get(
        identity(),
      )

    expect(stored?.baseRevisionId)
      .toBe(NEXT_REVISION_ID)

    expect(stored?.baseRevisionNumber)
      .toBe(2)

    expect(stored?.nodes)
      .toEqual(nodes(FURTHER_EDIT))
  })

  it('preserves source when a server save is still pending', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    capture.observe(
      workspace(ORIGINAL, {
        status: 'saving',

        dirty: false,
      }),
    )

    await capture.flush()

    const stored =
      await repository.get(
        identity(),
      )

    expect(stored?.nodes)
      .toEqual(nodes())
  })

  it('retains source following an uncertain mutation outcome', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED, {
        status: 'error',

        requiresReload: true,
      }),
    )

    await capture.flush()

    expect(
      await repository.get(
        identity(),
      ),
    ).not.toBeNull()
  })
})

// ============================================================
// 7. Independent draft identities
// ============================================================

describe('Independent research draft sessions', () => {
  it('keeps multiple editing sessions separate', async () => {
    const {
      capture,
      repository,
    } = setup()

    const otherIdentity =
      identity({
        draftId: OTHER_DRAFT_ID,
      })

    const other =
      createResearchDraftCapture(
        otherIdentity,
        repository,
      )

    capture.observe(
      workspace(EDITED),
    )

    other.observe(
      workspace(FURTHER_EDIT),
    )

    await Promise.all([
      capture.flush(),

      other.flush(),
    ])

    expect(
      await repository.list(
        identity(),
      ),
    ).toHaveLength(2)

    capture.observe(
      workspace(),
    )

    await capture.flush()

    expect(
      await repository.get(
        identity(),
      ),
    ).toBeNull()

    const preserved =
      await repository.get(
        otherIdentity,
      )

    expect(preserved?.nodes)
      .toEqual(nodes(FURTHER_EDIT))
  })

  it('can capture recovered source without deleting the original draft', async () => {
    const {
      capture,
      repository,
    } = setup()

    const originalIdentity =
      identity({
        draftId: OTHER_DRAFT_ID,
      })

    const original =
      await repository.save(
        originalIdentity,

        {
          baseRevisionId: REVISION_ID,

          baseRevisionNumber: 1,

          nodes: nodes(EDITED),
        },

        null,
      )

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    expect(
      await repository.get(
        originalIdentity,
      ),
    ).toEqual(original)

    expect(
      await repository.get(
        identity(),
      ),
    ).not.toBeNull()
  })
})

// ============================================================
// 8. Storage failures
// ============================================================

describe('Research draft storage failure handling', () => {
  it('reports a failed recovery write', async () => {
    const {
      capture,
      transport,
    } = setup()

    transport.save.mockRejectedValueOnce(
      new Error('Storage quota exceeded.'),
    )

    capture.observe(
      workspace(EDITED),
    )

    await expect(
      capture.flush(),
    ).resolves.toBe(false)

    expect(
      capture.getSnapshot(),
    ).toMatchObject({
      status: 'error',

      error: 'Storage quota exceeded.',
    })
  })

  it('retains the latest requested source while storage is unavailable', async () => {
    const {
      capture,
      repository,
      transport,
    } = setup()

    transport.save.mockRejectedValueOnce(
      new Error('Storage unavailable.'),
    )

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    capture.observe(
      workspace(FURTHER_EDIT),
    )

    expect(transport.save)
      .toHaveBeenCalledTimes(1)

    capture.retry()

    await expect(
      capture.flush(),
    ).resolves.toBe(true)

    const recovered =
      await repository.get(
        identity(),
      )

    expect(recovered?.nodes)
      .toEqual(nodes(FURTHER_EDIT))
  })

  it('retries draft deletion without losing generation information', async () => {
    const {
      capture,
      repository,
      transport,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    transport.remove.mockRejectedValueOnce(
      new Error('Deletion failed.'),
    )

    capture.observe(
      workspace(),
    )

    await capture.flush()

    expect(
      capture.getSnapshot(),
    ).toMatchObject({
      status: 'error',

      generation: 1,
    })

    capture.retry()

    await capture.flush()

    expect(
      await repository.get(
        identity(),
      ),
    ).toBeNull()
  })

  it('does not overwrite a draft after a generation conflict', async () => {
    const {
      capture,
      repository,
    } = setup()

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    const external =
      await repository.save(
        identity(),

        {
          baseRevisionId: REVISION_ID,

          baseRevisionNumber: 1,

          nodes: nodes('external changes'),
        },

        1,
      )

    capture.observe(
      workspace(FURTHER_EDIT),
    )

    await expect(
      capture.flush(),
    ).resolves.toBe(false)

    expect(
      await repository.get(
        identity(),
      ),
    ).toEqual(external)
  })
})

// ============================================================
// 9. Observable capture state
// ============================================================

describe('Research draft capture subscriptions', () => {
  it('publishes writing and committed states', async () => {
    const { capture } = setup()

    const states: string[] = []

    const unsubscribe =
      capture.subscribe(() => {
        states.push(
          capture.getSnapshot().status,
        )
      })

    capture.observe(
      workspace(EDITED),
    )

    await capture.flush()

    expect(states)
      .toContain('writing')

    expect(states)
      .toContain('stored')

    unsubscribe()
  })
})
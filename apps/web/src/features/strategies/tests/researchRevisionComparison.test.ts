import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  compareResearchRevisions,
  loadResearchRevisionComparison,
} from '../types/researchRevisionComparison'

import type {
  WorkspaceFile,
  WorkspaceFolder,
  WorkspaceNode,
} from '../types/workspace'

import type {
  HistoricalSnapshot,
  RevisionHistoryReader,
} from '../hooks/useResearchRevisionHistory'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

function file(
  id: string,
  name: string,
  content: string,
  parentId: string | null = null,
): WorkspaceFile {
  return {
    id,
    name,
    content,
    parentId,
    kind: 'file',
  }
}

function folder(
  id: string,
  name: string,
  parentId: string | null = null,
): WorkspaceFolder {
  return {
    id,
    name,
    parentId,
    kind: 'folder',
  }
}

function snapshot(
  revisionNumber: number,
  nodes: WorkspaceNode[] = [],
): HistoricalSnapshot {
  return {
    revision: {
      id:
        '33333333-3333-4333-8333-'
        + String(revisionNumber).padStart(12, '0'),

      projectId: PROJECT_ID,

      revisionNumber,

      formatVersion: '1.0',

      archiveDigest:
        `sha256:${'a'.repeat(64)}`,

      compressedSizeBytes: 1024,

      uncompressedSizeBytes: 4096,

      entryCount: nodes.length + 1,

      createdAtUtc:
        '2026-12-03T12:00:00Z',
    },

    nodes,
  }
}

// ============================================================
// 1. Basic workspace differences
// ============================================================

describe('Research revision comparison', () => {
  it('detects an added file', () => {
    const base = snapshot(1)

    const target = snapshot(2, [
      file('main', 'main.py', 'x = 1'),
    ])

    const result =
      compareResearchRevisions(base, target)

    expect(result.changes).toHaveLength(1)

    expect(result.changes[0]).toMatchObject({
      id: 'main',
      kinds: ['added'],
      before: null,
      beforePath: null,
      afterPath: 'main.py',
    })

    expect(result.summary.added).toBe(1)
  })

  it('detects a deleted file', () => {
    const base = snapshot(1, [
      file('main', 'main.py', 'x = 1'),
    ])

    const target = snapshot(2)

    const result =
      compareResearchRevisions(base, target)

    expect(result.changes[0]).toMatchObject({
      kinds: ['deleted'],
      beforePath: 'main.py',
      after: null,
      afterPath: null,
    })

    expect(result.summary.deleted).toBe(1)
  })

  it('detects modified Python source', () => {
    const base = snapshot(1, [
      file('signals', 'signals.py', 'lookback = 20'),
    ])

    const target = snapshot(2, [
      file('signals', 'signals.py', 'lookback = 50'),
    ])

    const result =
      compareResearchRevisions(base, target)

    expect(result.changes[0].kinds)
      .toEqual(['modified'])

    expect(result.summary.changed).toBe(1)
  })

  it('detects whitespace-only source changes', () => {
    const base = snapshot(1, [
      file('main', 'main.py', 'x = 1\n'),
    ])

    const target = snapshot(2, [
      file('main', 'main.py', 'x = 1\n\n'),
    ])

    expect(
      compareResearchRevisions(base, target)
        .changes[0].kinds,
    ).toEqual(['modified'])
  })

  it('ignores unchanged files', () => {
    const nodes = [
      file('main', 'main.py', 'x = 1'),
    ]

    const result =
      compareResearchRevisions(
        snapshot(1, nodes),
        snapshot(2, nodes),
      )

    expect(result.changes).toEqual([])

    expect(result.summary.unchanged).toBe(1)
  })

  it('ignores workspace node ordering', () => {
    const main =
      file('main', 'main.py', 'x = 1')

    const risk =
      file('risk', 'risk.py', 'risk = 0.01')

    const result =
      compareResearchRevisions(
        snapshot(1, [main, risk]),
        snapshot(2, [risk, main]),
      )

    expect(result.changes).toEqual([])
    expect(result.summary.unchanged).toBe(2)
  })

  it('handles empty revisions', () => {
    const result =
      compareResearchRevisions(
        snapshot(1),
        snapshot(2),
      )

    expect(result.changes).toEqual([])

    expect(result.summary).toEqual({
      added: 0,
      deleted: 0,
      changed: 0,
      unchanged: 0,
    })
  })
})

// ============================================================
// 2. Stable node identity and structure
// ============================================================

describe('Research revision structural differences', () => {
  it('detects a renamed file using its stable ID', () => {
    const base = snapshot(1, [
      file('model', 'model.py', 'x = 1'),
    ])

    const target = snapshot(2, [
      file('model', 'pricing.py', 'x = 1'),
    ])

    const result =
      compareResearchRevisions(base, target)

    expect(result.changes[0]).toMatchObject({
      id: 'model',
      kinds: ['renamed'],
      beforePath: 'model.py',
      afterPath: 'pricing.py',
    })

    expect(result.summary).toEqual({
      added: 0,
      deleted: 0,
      changed: 1,
      unchanged: 0,
    })
  })

  it('detects a relocated file', () => {
    const src = folder('src', 'src')

    const base = snapshot(1, [
      src,
      file('main', 'main.py', 'x = 1'),
    ])

    const target = snapshot(2, [
      src,
      file('main', 'main.py', 'x = 1', 'src'),
    ])

    const result =
      compareResearchRevisions(base, target)

    expect(result.changes[0]).toMatchObject({
      kinds: ['moved'],
      beforePath: 'main.py',
      afterPath: 'src/main.py',
    })
  })

  it('detects inherited path changes after a folder rename', () => {
    const base = snapshot(1, [
      folder('models', 'models'),

      file(
        'pricing',
        'pricing.py',
        'price = 10',
        'models',
      ),
    ])

    const target = snapshot(2, [
      folder('models', 'valuation'),

      file(
        'pricing',
        'pricing.py',
        'price = 10',
        'models',
      ),
    ])

    const result =
      compareResearchRevisions(base, target)

    const changedFolder =
      result.changes.find(
        (change) => change.id === 'models',
      )

    const changedFile =
      result.changes.find(
        (change) => change.id === 'pricing',
      )

    expect(changedFolder?.kinds)
      .toEqual(['renamed'])

    expect(changedFile).toMatchObject({
      kinds: ['path-changed'],
      beforePath: 'models/pricing.py',
      afterPath: 'valuation/pricing.py',
    })

    expect(result.summary.changed).toBe(2)
  })

  it('detects changes inherited from a moved ancestor', () => {
    const src = folder('src', 'src')

    const base = snapshot(1, [
      src,

      folder('models', 'models'),

      file(
        'pricing',
        'pricing.py',
        'price = 10',
        'models',
      ),
    ])

    const target = snapshot(2, [
      src,

      folder('models', 'models', 'src'),

      file(
        'pricing',
        'pricing.py',
        'price = 10',
        'models',
      ),
    ])

    const result =
      compareResearchRevisions(base, target)

    expect(
      result.changes.find(
        (change) => change.id === 'models',
      )?.kinds,
    ).toEqual(['moved'])

    expect(
      result.changes.find(
        (change) => change.id === 'pricing',
      ),
    ).toMatchObject({
      kinds: ['path-changed'],
      beforePath: 'models/pricing.py',
      afterPath: 'src/models/pricing.py',
    })
  })

  it('supports multiple changes to one file', () => {
    const src = folder('src', 'src')

    const base = snapshot(1, [
      src,

      file('model', 'model.py', 'x = 1'),
    ])

    const target = snapshot(2, [
      src,

      file(
        'model',
        'pricing.py',
        'x = 2',
        'src',
      ),
    ])

    const result =
      compareResearchRevisions(base, target)

    expect(result.changes[0].kinds).toEqual([
      'renamed',
      'moved',
      'modified',
    ])

    expect(result.summary.changed).toBe(1)
  })

  it('does not infer a rename from identical file content', () => {
    const base = snapshot(1, [
      file('old-id', 'main.py', 'x = 1'),
    ])

    const target = snapshot(2, [
      file('new-id', 'main.py', 'x = 1'),
    ])

    const result =
      compareResearchRevisions(base, target)

    expect(result.summary.added).toBe(1)
    expect(result.summary.deleted).toBe(1)
    expect(result.summary.changed).toBe(0)
  })

  it('detects an added folder', () => {
    const result =
      compareResearchRevisions(
        snapshot(1),

        snapshot(2, [
          folder('src', 'src'),
        ]),
      )

    expect(result.changes[0].kinds)
      .toEqual(['added'])

    expect(result.changes[0].after?.kind)
      .toBe('folder')
  })

  it('detects a changed node type', () => {
    const result =
      compareResearchRevisions(
        snapshot(1, [
          folder('item', 'item'),
        ]),

        snapshot(2, [
          file('item', 'item', 'content'),
        ]),
      )

    expect(result.changes[0].kinds)
      .toEqual(['type-changed'])
  })

  it('supports reverse comparison direction', () => {
    const older = snapshot(1)

    const newer = snapshot(2, [
      file('main', 'main.py', 'x = 1'),
    ])

    const forward =
      compareResearchRevisions(older, newer)

    const reverse =
      compareResearchRevisions(newer, older)

    expect(forward.summary.added).toBe(1)
    expect(reverse.summary.deleted).toBe(1)
  })
})

// ============================================================
// 3. Validation and isolation
// ============================================================

describe('Research revision comparison validation', () => {
  it('rejects revisions from different projects', () => {
    const base = snapshot(1)
    const target = snapshot(2)

    target.revision.projectId =
      OTHER_PROJECT_ID

    expect(() =>
      compareResearchRevisions(base, target),
    ).toThrow('different projects')
  })

  it('rejects comparing a revision with itself', () => {
    const base = snapshot(1)

    expect(() =>
      compareResearchRevisions(base, base),
    ).toThrow('distinct workspace revisions')
  })

  it('rejects invalid historical workspace structure', () => {
    const base = snapshot(1)

    const target = snapshot(2, [
      file(
        'main',
        'main.py',
        'x = 1',
        'missing-parent',
      ),
    ])

    expect(() =>
      compareResearchRevisions(base, target),
    ).toThrow('invalid historical workspace')
  })

  it('preserves the original snapshots', () => {
    const base = snapshot(1, [
      file('main', 'main.py', 'x = 1'),
    ])

    const target = snapshot(2, [
      file('main', 'main.py', 'x = 2'),
    ])

    const originalBase = structuredClone(base)
    const originalTarget = structuredClone(target)

    compareResearchRevisions(base, target)

    expect(base).toEqual(originalBase)
    expect(target).toEqual(originalTarget)
  })

  it('returns independent node objects', () => {
    const base = snapshot(1, [
      file('main', 'main.py', 'x = 1'),
    ])

    const target = snapshot(2, [
      file('main', 'main.py', 'x = 2'),
    ])

    const result =
      compareResearchRevisions(base, target)

    const changed = result.changes[0].after

    if (changed?.kind === 'file') {
      changed.content = 'changed locally'
    }

    expect(target.nodes[0]).toMatchObject({
      content: 'x = 2',
    })
  })
})

// ============================================================
// 4. Historical source loading
// ============================================================

function setup() {
  const base = snapshot(1, [
    file('main', 'main.py', 'x = 1'),
  ])

  const target = snapshot(2, [
    file('main', 'main.py', 'x = 2'),
  ])

  const reader = {
    loadRevision:
      vi.fn<RevisionHistoryReader['loadRevision']>(),
  }

  reader.loadRevision.mockImplementation(
    async (_projectId, revisionId) => {
      if (revisionId === base.revision.id) {
        return base
      }

      if (revisionId === target.revision.id) {
        return target
      }

      throw new Error('Unknown revision')
    },
  )

  return {
    base,
    target,
    reader,
  }
}

describe('Historical revision comparison retrieval', () => {
  it('loads both selected historical revisions', async () => {
    const { base, target, reader } = setup()

    const signal = new AbortController().signal

    const result =
      await loadResearchRevisionComparison(
        PROJECT_ID,
        base.revision,
        target.revision,
        signal,
        reader,
      )

    expect(reader.loadRevision)
      .toHaveBeenCalledTimes(2)

    expect(reader.loadRevision)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        base.revision.id,
        signal,
      )

    expect(reader.loadRevision)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        target.revision.id,
        signal,
      )

    expect(result.summary.changed).toBe(1)
  })

  it('rejects a mismatched historical response', async () => {
    const { base, target, reader } = setup()

    reader.loadRevision.mockResolvedValueOnce(
      target,
    )

    await expect(
      loadResearchRevisionComparison(
        PROJECT_ID,
        base.revision,
        target.revision,
        undefined,
        reader,
      ),
    ).rejects.toThrow(
      'does not match',
    )
  })

  it('rejects changed immutable revision metadata', async () => {
    const { base, target, reader } = setup()

    reader.loadRevision.mockResolvedValueOnce({
      ...base,

      revision: {
        ...base.revision,

        archiveDigest:
          `sha256:${'b'.repeat(64)}`,
      },
    })

    await expect(
      loadResearchRevisionComparison(
        PROJECT_ID,
        base.revision,
        target.revision,
        undefined,
        reader,
      ),
    ).rejects.toThrow(
      'does not match',
    )
  })

  it('rejects an invalid project before loading source', async () => {
    const { base, target, reader } = setup()

    await expect(
      loadResearchRevisionComparison(
        OTHER_PROJECT_ID,
        base.revision,
        target.revision,
        undefined,
        reader,
      ),
    ).rejects.toThrow(
      'do not belong to this project',
    )

    expect(reader.loadRevision)
      .not.toHaveBeenCalled()
  })

  it('preserves historical retrieval errors', async () => {
    const { base, target, reader } = setup()

    reader.loadRevision.mockRejectedValueOnce(
      new Error('Historical source unavailable'),
    )

    await expect(
      loadResearchRevisionComparison(
        PROJECT_ID,
        base.revision,
        target.revision,
        undefined,
        reader,
      ),
    ).rejects.toThrow(
      'Historical source unavailable',
    )
  })

  it('does not retrieve source after prior cancellation', async () => {
    const { base, target, reader } = setup()

    const controller = new AbortController()

    controller.abort()

    await expect(
      loadResearchRevisionComparison(
        PROJECT_ID,
        base.revision,
        target.revision,
        controller.signal,
        reader,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(reader.loadRevision)
      .not.toHaveBeenCalled()
  })

  it('rejects source arriving after cancellation', async () => {
    const { base, target, reader } = setup()

    const controller = new AbortController()

    reader.loadRevision.mockImplementationOnce(
      async () => {
        controller.abort()
        return base
      },
    )

    await expect(
      loadResearchRevisionComparison(
        PROJECT_ID,
        base.revision,
        target.revision,
        controller.signal,
        reader,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })
  })
})
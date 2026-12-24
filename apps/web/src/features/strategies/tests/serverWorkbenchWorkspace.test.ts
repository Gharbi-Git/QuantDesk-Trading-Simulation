import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createServerWorkbenchWorkspace,
  getServerWorkspaceDirtyIds,
  hasServerWorkspacePendingChanges,
  serverWorkbenchLayoutOwnerId,
} from '../hooks/serverWorkbenchWorkspace'

import {
  createServerResearchWorkspace,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerWorkspacePersistence,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerWorkspaceSnapshot,
  ServerWorkspaceSaveResult,
} from '../api/researchWorkspaceAdapter'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const NEXT_REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

const TIMESTAMP =
  '2026-12-02T10:00:00Z'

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
    {
      id: 'readme',
      parentId: null,
      name: 'README.md',
      kind: 'file',
      content: '# Research\n',
    },
  ]
}

function snapshot(
  number = 1,
  content = 'lookback = 20\n',
): ServerWorkspaceSnapshot {
  const id = number === 1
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

    revision: {
      id,
      projectId: PROJECT_ID,
      revisionNumber: number,
      formatVersion: '1.0',

      archiveDigest:
        `sha256:${'a'.repeat(64)}`,

      compressedSizeBytes: 500,
      uncompressedSizeBytes: 1000,
      entryCount: 4,
      createdAtUtc: TIMESTAMP,
    },

    nodes: nodes(content),
  }
}

function saveResult(
  content = 'lookback = 50\n',
): ServerWorkspaceSaveResult {
  const saved = snapshot(2, content)

  if (!saved.revision) {
    throw new Error('Missing revision.')
  }

  return {
    ...saved,
    revision: saved.revision,
    createdNewRevision: true,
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

  function bridge() {
    return createServerWorkbenchWorkspace(
      controller,
    )
  }

  return {
    persistence,
    controller,
    bridge,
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
// 2. Browser layout storage isolation
// ============================================================

describe('Server workbench layout isolation', () => {
  it('uses a separate server layout namespace', () => {
    expect(
      serverWorkbenchLayoutOwnerId('player-1'),
    ).toBe('server/player-1')
  })

  it('does not reuse the original local owner namespace', () => {
    expect(
      serverWorkbenchLayoutOwnerId('player-1'),
    ).not.toBe('player-1')
  })

  it('keeps different accounts isolated', () => {
    expect(
      serverWorkbenchLayoutOwnerId('player-1'),
    ).not.toBe(
      serverWorkbenchLayoutOwnerId('player-2'),
    )
  })
})

// ============================================================
// 3. Workspace presentation
// ============================================================

describe('Server workbench presentation', () => {
  it('exposes the loaded workspace to the editor', async () => {
    const { bridge } =
      await readyWorkspace()

    const workspace = bridge()

    expect(workspace.nodes)
      .toEqual(nodes())

    expect(workspace.dirty)
      .toBe(false)

    expect(workspace.dirtyIds.size)
      .toBe(0)

    expect(workspace.saveError)
      .toBeNull()
  })

  it('displays the confirmed server revision', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(bridge().status)
      .toBe('Saved to server · Revision #1')
  })

  it('displays unsaved server changes', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    expect(bridge().dirty)
      .toBe(true)

    expect(bridge().status)
      .toBe('Unsaved server changes')
  })

  it('exposes backend save errors', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        409,
        'WORKSPACE_REVISION_CONFLICT',
        'Revision has changed.',
      ),
    )

    await bridge().save()

    expect(bridge().saveError)
      .toBe('Revision has changed.')

    expect(bridge().status)
      .toBe('Revision conflict — reload required')
  })
})

// ============================================================
// 4. Dirty file indicators
// ============================================================

describe('Server workbench dirty files', () => {
  it('does not mark unchanged nodes as dirty', () => {
    expect(
      getServerWorkspaceDirtyIds(
        nodes(),
        nodes(),
      ).size,
    ).toBe(0)
  })

  it('detects modified source files', () => {
    expect(
      getServerWorkspaceDirtyIds(
        nodes('lookback = 50\n'),
        nodes(),
      ),
    ).toEqual(
      new Set(['main']),
    )
  })

  it('detects renamed files', () => {
    const changed = nodes()

    changed[1].name = 'research.py'

    expect(
      getServerWorkspaceDirtyIds(
        changed,
        nodes(),
      ),
    ).toEqual(
      new Set(['main']),
    )
  })

  it('detects moved files', () => {
    const changed = nodes()

    changed[1].parentId = null

    expect(
      getServerWorkspaceDirtyIds(
        changed,
        nodes(),
      ),
    ).toEqual(
      new Set(['main']),
    )
  })

  it('detects new folders', () => {
    const changed: WorkspaceNode[] = [
      ...nodes(),
      {
        id: 'models',
        name: 'models',
        parentId: null,
        kind: 'folder',
      },
    ]

    expect(
      getServerWorkspaceDirtyIds(
        changed,
        nodes(),
      ),
    ).toEqual(
      new Set(['models']),
    )
  })

  it('detects new files', () => {
    const changed: WorkspaceNode[] = [
      ...nodes(),
      {
        id: 'model',
        name: 'model.py',
        parentId: null,
        kind: 'file',
        content: '',
      },
    ]

    expect(
      getServerWorkspaceDirtyIds(
        changed,
        nodes(),
      ),
    ).toEqual(
      new Set(['model']),
    )
  })

  it('does not depend on node array ordering', () => {
    expect(
      getServerWorkspaceDirtyIds(
        nodes().reverse(),
        nodes(),
      ).size,
    ).toBe(0)
  })
})

// ============================================================
// 5. Workspace creation
// ============================================================

describe('Server workbench creation', () => {
  it('creates a file with a stable generated identifier', async () => {
    const {
      bridge,
      controller,
    } = await readyWorkspace()

    const id = bridge().create(
      'file',
      'src',
      'signals.py',
    )

    expect(
      controller.getSnapshot().nodes,
    ).toContainEqual({
      id,
      parentId: 'src',
      name: 'signals.py',
      kind: 'file',
      content: '',
    })

    expect(
      bridge().dirtyIds.has(id),
    ).toBe(true)
  })

  it('creates an empty folder', async () => {
    const { bridge } =
      await readyWorkspace()

    const id = bridge().create(
      'folder',
      null,
      'models',
    )

    expect(bridge().nodes)
      .toContainEqual({
        id,
        parentId: null,
        name: 'models',
        kind: 'folder',
      })
  })

  it('normalizes surrounding filename whitespace', async () => {
    const { bridge } =
      await readyWorkspace()

    const id = bridge().create(
      'file',
      null,
      '  research.py  ',
    )

    expect(
      bridge().nodes.find(
        (node) => node.id === id,
      )?.name,
    ).toBe('research.py')
  })

  it('rejects duplicate sibling filenames', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(() =>
      bridge().create(
        'file',
        'src',
        'MAIN.py',
      ),
    ).toThrow()
  })

  it('rejects a nonexistent parent folder', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(() =>
      bridge().create(
        'file',
        'missing',
        'model.py',
      ),
    ).toThrow()
  })

  it('uses the latest state even through an old bridge instance', async () => {
    const { bridge } =
      await readyWorkspace()

    const workspace = bridge()

    workspace.create(
      'file',
      null,
      'research.py',
    )

    expect(() =>
      workspace.create(
        'file',
        null,
        'research.py',
      ),
    ).toThrow()
  })

  it('does not submit HTTP saves during file creation', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    bridge().create(
      'file',
      null,
      'research.py',
    )

    expect(persistence.save)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 6. Rename and source editing
// ============================================================

describe('Server workbench source editing', () => {
  it('renames a file without changing its identifier', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().rename(
      'main',
      'strategy.py',
    )

    expect(bridge().nodes)
      .toContainEqual({
        id: 'main',
        parentId: 'src',
        name: 'strategy.py',
        kind: 'file',
        content: 'lookback = 20\n',
      })
  })

  it('does not mark an unchanged rename as dirty', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().rename(
      'main',
      'main.py',
    )

    expect(bridge().dirty)
      .toBe(false)
  })

  it('rejects renaming an unavailable node', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(() =>
      bridge().rename(
        'missing',
        'strategy.py',
      ),
    ).toThrow()
  })

  it('updates Python source code', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    expect(bridge().nodes)
      .toContainEqual({
        id: 'main',
        parentId: 'src',
        name: 'main.py',
        kind: 'file',
        content: 'lookback = 50\n',
      })
  })

  it('preserves Unicode and original line endings', async () => {
    const { bridge } =
      await readyWorkspace()

    const content =
      '# Analyse financière 📈\r\nlookback = 50\r\n'

    bridge().updateFile(
      'main',
      content,
    )

    expect(bridge().nodes)
      .toContainEqual({
        id: 'main',
        parentId: 'src',
        name: 'main.py',
        kind: 'file',
        content,
      })
  })

  it('ignores updates to deleted files', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().remove('main')

    const previous = bridge().nodes

    bridge().updateFile(
      'main',
      'unexpected source',
    )

    expect(bridge().nodes)
      .toEqual(previous)
  })

  it('does not turn folders into source files', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().updateFile(
      'src',
      'invalid folder content',
    )

    expect(bridge().dirty)
      .toBe(false)
  })
})

// ============================================================
// 7. Duplicate, move and delete operations
// ============================================================

describe('Server workbench hierarchy operations', () => {
  it('duplicates file content using a new identifier', async () => {
    const { bridge } =
      await readyWorkspace()

    const duplicateId =
      bridge().duplicate('main')

    expect(duplicateId)
      .not.toBe('main')

    expect(bridge().nodes)
      .toContainEqual({
        id: duplicateId,
        parentId: 'src',
        name: 'main copy.py',
        kind: 'file',
        content: 'lookback = 20\n',
      })
  })

  it('rejects attempts to duplicate folders', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(() =>
      bridge().duplicate('src'),
    ).toThrow()
  })

  it('moves files without changing their source or identifier', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(
      bridge().move('main', null),
    ).toBe(true)

    expect(bridge().nodes)
      .toContainEqual({
        id: 'main',
        parentId: null,
        name: 'main.py',
        kind: 'file',
        content: 'lookback = 20\n',
      })
  })

  it('recognizes unchanged folder destinations', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(
      bridge().move('main', 'src'),
    ).toBe(false)

    expect(bridge().dirty)
      .toBe(false)
  })

  it('rejects moving a folder into itself', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(() =>
      bridge().move('src', 'src'),
    ).toThrow()
  })

  it('rejects using files as destinations', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(() =>
      bridge().move('main', 'readme'),
    ).toThrow()
  })

  it('removes an individual file', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(
      bridge().remove('main'),
    ).toEqual(
      new Set(['main']),
    )

    expect(
      bridge().nodes.some(
        (node) => node.id === 'main',
      ),
    ).toBe(false)
  })

  it('removes a folder and its descendants', async () => {
    const { bridge } =
      await readyWorkspace()

    const removed =
      bridge().remove('src')

    expect(removed)
      .toEqual(
        new Set(['src', 'main']),
      )

    expect(bridge().nodes)
      .toHaveLength(1)

    expect(bridge().nodes[0].id)
      .toBe('readme')
  })

  it('marks workspace deletion as unsaved', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().remove('main')

    expect(bridge().dirty)
      .toBe(true)

    expect(
      bridge().hasPendingChanges?.(),
    ).toBe(true)
  })
})

// ============================================================
// 8. Asynchronous saving
// ============================================================

describe('Server workbench saving', () => {
  it('saves through the existing workspace controller', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    persistence.save.mockResolvedValueOnce(
      saveResult(),
    )

    await expect(
      bridge().save(),
    ).resolves.toBe(true)

    expect(persistence.save)
      .toHaveBeenCalledTimes(1)

    expect(bridge().dirty)
      .toBe(false)

    expect(bridge().dirtyIds.size)
      .toBe(0)

    expect(bridge().status)
      .toBe('Saved to server · Revision #2')
  })

  it('reports a pending asynchronous save', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    const request =
      deferred<ServerWorkspaceSaveResult>()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    persistence.save.mockReturnValueOnce(
      request.promise,
    )

    const saving = bridge().save()

    expect(
      bridge().isSaving?.(),
    ).toBe(true)

    expect(bridge().status)
      .toBe('Saving to server...')

    request.resolve(saveResult())

    await saving

    expect(
      bridge().isSaving?.(),
    ).toBe(false)
  })

  it('preserves edits performed during saving', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    const request =
      deferred<ServerWorkspaceSaveResult>()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    persistence.save.mockReturnValueOnce(
      request.promise,
    )

    const saving = bridge().save()

    bridge().updateFile(
      'main',
      'lookback = 100\n',
    )

    request.resolve(saveResult())

    await saving

    expect(bridge().dirty)
      .toBe(true)

    expect(bridge().dirtyIds)
      .toEqual(
        new Set(['main']),
      )

    expect(
      bridge().hasPendingChanges?.(),
    ).toBe(true)
  })

  it('exposes the latest dirty state through an old bridge instance', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    const workspace = bridge()

    expect(
      workspace.hasPendingChanges?.(),
    ).toBe(false)

    workspace.updateFile(
      'main',
      'lookback = 50\n',
    )

    expect(
      workspace.hasPendingChanges?.(),
    ).toBe(true)

    persistence.save.mockResolvedValueOnce(
      saveResult(),
    )

    await workspace.save()

    expect(
      workspace.hasPendingChanges?.(),
    ).toBe(false)
  })
})

// ============================================================
// 9. Navigation protection
// ============================================================

describe('Server workbench navigation protection', () => {
  it('does not require protection before loading', () => {
    const { controller } = setup()

    expect(
      hasServerWorkspacePendingChanges(
        controller.getSnapshot(),
      ),
    ).toBe(false)
  })

  it('allows navigation from a clean workspace', async () => {
    const { bridge } =
      await readyWorkspace()

    expect(
      bridge().hasPendingChanges?.(),
    ).toBe(false)
  })

  it('protects unsaved working copies', async () => {
    const { bridge } =
      await readyWorkspace()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    expect(
      bridge().hasPendingChanges?.(),
    ).toBe(true)
  })

  it('protects active writes even when the working copy matches the old baseline', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    const request =
      deferred<ServerWorkspaceSaveResult>()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    persistence.save.mockReturnValueOnce(
      request.promise,
    )

    const saving = bridge().save()

    bridge().updateFile(
      'main',
      'lookback = 20\n',
    )

    expect(bridge().dirty)
      .toBe(false)

    expect(
      bridge().hasPendingChanges?.(),
    ).toBe(true)

    request.resolve(saveResult())

    await saving

    expect(bridge().dirty)
      .toBe(true)
  })

  it('requires reconciliation after uncertain mutation outcomes', async () => {
    const {
      bridge,
      persistence,
    } = await readyWorkspace()

    bridge().updateFile(
      'main',
      'lookback = 50\n',
    )

    persistence.save.mockRejectedValueOnce(
      new ResearchApiError(
        0,
        'NETWORK_ERROR',
        'Connection interrupted.',
      ),
    )

    await bridge().save()

    expect(
      bridge().hasPendingChanges?.(),
    ).toBe(true)

    expect(
      bridge().isSaving?.(),
    ).toBe(false)
  })
})

// ============================================================
// 10. Unavailable workspace protection
// ============================================================

describe('Unavailable server workbench', () => {
  it('rejects file creation before loading', () => {
    const { bridge } = setup()

    expect(() =>
      bridge().create(
        'file',
        null,
        'main.py',
      ),
    ).toThrow()
  })

  it('rejects renaming before loading', () => {
    const { bridge } = setup()

    expect(() =>
      bridge().rename(
        'main',
        'strategy.py',
      ),
    ).toThrow()
  })

  it('ignores premature editor change notifications', () => {
    const { bridge } = setup()

    expect(() =>
      bridge().updateFile(
        'main',
        'lookback = 50\n',
      ),
    ).not.toThrow()

    expect(bridge().nodes)
      .toEqual([])
  })
})
describe('atomic project file import', () => {
  it('adds the entire text file without an intermediate empty node', async () => {
    const { bridge, controller } = await readyWorkspace()
    const workspace = bridge()
    const content = 'day,value\n1,100\n'
    const id = workspace.importFile!(null, 'imported.csv', content)
    expect(controller.getSnapshot().nodes.find(node=>node.id===id)).toMatchObject({
      name:'imported.csv', parentId:null, content, kind:'file'
    })
    expect(controller.getSnapshot().dirty).toBe(true)
  })
  it('rejects duplicates, invalid parent and oversized text without changing the workspace', async () => {
    const { bridge, controller } = await readyWorkspace()
    const workspace=bridge()
    workspace.importFile!(null,'unique.csv','x\n1\n')
    const before=controller.getSnapshot().nodes
    expect(()=>workspace.importFile!(null,'UNIQUE.csv','different')).toThrow()
    expect(()=>workspace.importFile!('missing-folder','new.csv','data')).toThrow()
    expect(()=>workspace.importFile!(null,'huge.csv','x'.repeat(2*1024*1024+1))).toThrow()
    expect(controller.getSnapshot().nodes).toEqual(before)
  })
})

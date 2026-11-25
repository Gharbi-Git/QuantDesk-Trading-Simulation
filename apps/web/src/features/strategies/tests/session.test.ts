
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  defaultSession,
  editorViewsKey,
  getProjectActivity,
  loadEditorView,
  loadSession,
  normalizeSession,
  recentProjectKey,
  recordProjectOpened,
  rememberActiveProject,
  removeProjectSession,
  restoreActiveProject,
  saveEditorView,
  saveSession,
  sessionKey,
  sortRecentProjects,
} from '../types/session'

import {
  saveProjects,
  workspaceKey,
} from '../types/projects'

import type {
  ResearchProject,
} from '../types/projects'

import type {
  WorkspaceNode,
} from '../types/workspace'

function memoryStorage() {
  const data = new Map<string, string>()

  return {
    getItem: (key: string) =>
      data.get(key) ?? null,

    setItem: (key: string, value: string) => {
      data.set(key, value)
    },

    removeItem: (key: string) => {
      data.delete(key)
    },
  }
}

const nodes: WorkspaceNode[] = [
  {
    id: 'folder-1',
    parentId: null,
    name: 'strategies',
    kind: 'folder',
  },
  {
    id: 'file-1',
    parentId: 'folder-1',
    name: 'main.py',
    kind: 'file',
    content: 'print("research")',
  },
  {
    id: 'file-2',
    parentId: null,
    name: 'signals.py',
    kind: 'file',
    content: '',
  },
]

const projects: ResearchProject[] = [
  {
    id: 'momentum',
    name: 'momentum-research',
    template: 'momentum',
  },
  {
    id: 'options',
    name: 'options-pricing',
    template: 'options',
  },
]

describe('Research session persistence', () => {
  it('initializes a new workbench session', () => {
    const session = defaultSession(nodes)

    expect(session.openTabs).toEqual(['file-1'])
    expect(session.activeFileId).toBe('file-1')
    expect(session.sidebarWidth).toBe(240)
    expect(session.outputHeight).toBe(190)
  })

  it('restores a saved workbench layout', () => {
    const storage = memoryStorage()

    const session = {
      ...defaultSession(nodes),

      openTabs: ['file-1', 'file-2'],
      activeFileId: 'file-2',
      expandedFolderIds: ['folder-1'],
      sidebarWidth: 320,
      outputHeight: 270,
      outputVisible: false,
    }

    expect(
      saveSession(
        storage,
        'user-1',
        'project-1',
        session,
      ),
    ).toBe(true)

    expect(
      loadSession(
        storage,
        'user-1',
        'project-1',
        nodes,
      ),
    ).toEqual(session)
  })

  it('preserves an intentionally empty editor', () => {
    const session = normalizeSession(
      {
        openTabs: [],
        activeFileId: null,
      },
      nodes,
    )

    expect(session.openTabs).toEqual([])
    expect(session.activeFileId).toBeNull()
  })

  it('removes invalid and duplicate identifiers', () => {
    const session = normalizeSession(
      {
        openTabs: [
          'file-1',
          'deleted-file',
          'file-1',
          'folder-1',
        ],

        activeFileId: 'deleted-file',

        expandedFolderIds: [
          'folder-1',
          'deleted-folder',
          'file-2',
        ],
      },
      nodes,
    )

    expect(session.openTabs).toEqual(['file-1'])
    expect(session.activeFileId).toBe('file-1')

    expect(session.expandedFolderIds)
      .toEqual(['folder-1'])
  })

  it('clamps restored panel dimensions', () => {
    const session = normalizeSession(
      {
        sidebarWidth: 900,
        outputHeight: 20,
      },
      nodes,
    )

    expect(session.sidebarWidth).toBe(480)
    expect(session.outputHeight).toBe(100)
  })

  it('recovers from malformed session storage', () => {
    const storage = memoryStorage()

    storage.setItem(
      sessionKey('user-1', 'project-1'),
      '{invalid json',
    )

    expect(
      loadSession(
        storage,
        'user-1',
        'project-1',
        nodes,
      ),
    ).toEqual(defaultSession(nodes))
  })

  it('restores editor positions independently', () => {
    const storage = memoryStorage()

    const view = {
      lineNumber: 25,
      column: 12,
      scrollTop: 450,
      scrollLeft: 20,
    }

    expect(
      saveEditorView(
        storage,
        'user-1',
        'project-1',
        'file-1',
        view,
      ),
    ).toBe(true)

    expect(
      loadEditorView(
        storage,
        'user-1',
        'project-1',
        'file-1',
      ),
    ).toEqual(view)

    expect(
      loadEditorView(
        storage,
        'user-1',
        'project-1',
        'file-2',
      ),
    ).toBeNull()

    expect(
      loadEditorView(
        storage,
        'user-1',
        'project-2',
        'file-1',
      ),
    ).toBeNull()

    expect(
      loadEditorView(
        storage,
        'user-2',
        'project-1',
        'file-1',
      ),
    ).toBeNull()
  })

  it('rejects invalid editor view data', () => {
    const storage = memoryStorage()

    storage.setItem(
      editorViewsKey('user-1', 'project-1'),
      JSON.stringify({
        'file-1': {
          lineNumber: 'invalid',
          column: 2,
          scrollTop: 0,
          scrollLeft: 0,
        },
      }),
    )

    expect(
      loadEditorView(
        storage,
        'user-1',
        'project-1',
        'file-1',
      ),
    ).toBeNull()
  })

  it('retrieves project activity timestamps', () => {
    const storage = memoryStorage()

    const openedAt =
      '2026-11-25T20:30:00.000Z'

    const savedAt =
      '2026-11-25T20:25:00.000Z'

    recordProjectOpened(
      storage,
      'user-1',
      'momentum',
      openedAt,
    )

    storage.setItem(
      workspaceKey('user-1', 'momentum'),
      JSON.stringify({
        version: 1,
        nodes,
        savedAt,
      }),
    )

    expect(
      getProjectActivity(
        storage,
        'user-1',
        'momentum',
      ),
    ).toEqual({
      lastOpenedAt: openedAt,
      lastModifiedAt: savedAt,
    })
  })

  it('sorts projects by most recent opening', () => {
    const storage = memoryStorage()

    recordProjectOpened(
      storage,
      'user-1',
      'momentum',
      '2026-11-24T20:00:00.000Z',
    )

    recordProjectOpened(
      storage,
      'user-1',
      'options',
      '2026-11-25T20:00:00.000Z',
    )

    expect(
      sortRecentProjects(
        projects,
        storage,
        'user-1',
      ).map((project) => project.id),
    ).toEqual(['options', 'momentum'])
  })

  it('restores the active project for its owner', () => {
    const storage = memoryStorage()
    const tabStorage = memoryStorage()

    rememberActiveProject(
      tabStorage,
      'user-1',
      'momentum',
    )

    expect(
      restoreActiveProject(
        storage,
        tabStorage,
        'user-1',
      )?.id,
    ).toBe('momentum')

    expect(
      restoreActiveProject(
        storage,
        tabStorage,
        'user-2',
      ),
    ).toBeNull()

    rememberActiveProject(
      tabStorage,
      'user-1',
      null,
    )

    expect(
      restoreActiveProject(
        storage,
        tabStorage,
        'user-1',
      ),
    ).toBeNull()
  })

  it('does not reopen a deleted project', () => {
    const storage = memoryStorage()
    const tabStorage = memoryStorage()

    rememberActiveProject(
      tabStorage,
      'user-1',
      'momentum',
    )

    saveProjects(
      storage,
      'user-1',
      [],
    )

    expect(
      restoreActiveProject(
        storage,
        tabStorage,
        'user-1',
      ),
    ).toBeNull()
  })

  it('cleans session metadata without touching files', () => {
    const storage = memoryStorage()

    const owner = 'user-1'
    const project = 'project-1'

    storage.setItem(
      sessionKey(owner, project),
      '{}',
    )

    storage.setItem(
      editorViewsKey(owner, project),
      '{}',
    )

    storage.setItem(
      recentProjectKey(owner, project),
      '2026-11-25T20:00:00.000Z',
    )

    const files = JSON.stringify({
      version: 1,
      nodes,
    })

    storage.setItem(
      workspaceKey(owner, project),
      files,
    )

    removeProjectSession(
      storage,
      owner,
      project,
    )

    expect(
      storage.getItem(sessionKey(owner, project)),
    ).toBeNull()

    expect(
      storage.getItem(editorViewsKey(owner, project)),
    ).toBeNull()

    expect(
      storage.getItem(recentProjectKey(owner, project)),
    ).toBeNull()

    expect(
      storage.getItem(workspaceKey(owner, project)),
    ).toBe(files)
  })
})


import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  editorTabsKey,
  emptyTabState,
  getActiveAfterClose,
  getAncestorFolderIds,
  getClosableTabs,
  getReopenCandidate,
  loadEditorTabs,
  moveEditorTab,
  normalizeTabState,
  orderEditorTabs,
  parseEditorPosition,
  recordClosedTabs,
  recordOpenedTab,
  removeDeletedTabs,
  saveEditorTabs,
  togglePinnedTab,
} from '../types/editorTabs'

import {
  resolveWorkbenchShortcut,
} from '../types/commands'

import {
  removeProjectSession,
} from '../types/session'

import type {
  WorkspaceNode,
} from '../types/workspace'

function memoryStorage() {
  const data =
    new Map<string, string>()

  return {
    getItem: (key: string) =>
      data.get(key) ?? null,

    setItem: (
      key: string,
      value: string,
    ) => {
      data.set(key, value)
    },

    removeItem: (key: string) => {
      data.delete(key)
    },
  }
}

describe('Editor tab persistence', () => {
  it('places pinned tabs first without duplicates', () => {
    expect(
      orderEditorTabs(
        ['a', 'b', 'c', 'b', 'd'],
        ['c', 'b'],
      ),
    ).toEqual([
      'b', 'c', 'a', 'd',
    ])
  })

  it('normalizes invalid and duplicate metadata', () => {
    expect(
      normalizeTabState(
        {
          pinnedIds: [
            'a',
            'a',
            'deleted',
            'c',
          ],

          recentlyClosedIds: [
            'c',
            'c',
            'a',
            'deleted',
          ],
        },
        ['a', 'b', 'c'],
        ['a', 'b'],
      ),
    ).toEqual({
      pinnedIds: ['a'],
      recentlyClosedIds: ['c'],
    })
  })

  it('recovers from malformed storage', () => {
    const storage =
      memoryStorage()

    storage.setItem(
      editorTabsKey('user', 'project'),
      '{invalid',
    )

    expect(
      loadEditorTabs(
        storage,
        'user',
        'project',
        ['a'],
        ['a'],
      ),
    ).toEqual(emptyTabState())
  })

  it('persists metadata independently by account and project', () => {
    const storage =
      memoryStorage()

    const state = {
      pinnedIds: ['a'],
      recentlyClosedIds: ['b'],
    }

    expect(
      saveEditorTabs(
        storage,
        'user-1',
        'project-1',
        state,
      ),
    ).toBe(true)

    expect(
      loadEditorTabs(
        storage,
        'user-1',
        'project-1',
        ['a', 'b'],
        ['a'],
      ),
    ).toEqual(state)

    expect(
      loadEditorTabs(
        storage,
        'user-2',
        'project-1',
        ['a', 'b'],
        ['a'],
      ),
    ).toEqual(emptyTabState())

    expect(
      loadEditorTabs(
        storage,
        'user-1',
        'project-2',
        ['a', 'b'],
        ['a'],
      ),
    ).toEqual(emptyTabState())
  })

  it('toggles a tab pin', () => {
    const pinned = togglePinnedTab(
      emptyTabState(),
      'a',
    )

    expect(
      pinned.pinnedIds,
    ).toEqual(['a'])

    expect(
      togglePinnedTab(
        pinned,
        'a',
      ).pinnedIds,
    ).toEqual([])
  })

  it('records closed tabs and removes their pins', () => {
    const state = recordClosedTabs(
      {
        pinnedIds: ['a', 'b'],
        recentlyClosedIds: ['c'],
      },
      ['a', 'c'],
    )

    expect(state).toEqual({
      pinnedIds: ['b'],
      recentlyClosedIds: ['a', 'c'],
    })
  })

  it('limits closed tab history to 30 files', () => {
    const ids = Array.from(
      { length: 40 },
      (_, index) => `file-${index}`,
    )

    expect(
      recordClosedTabs(
        emptyTabState(),
        ids,
      ).recentlyClosedIds,
    ).toEqual(ids.slice(0, 30))
  })

  it('skips deleted or already-open files when reopening', () => {
    expect(
      getReopenCandidate(
        {
          pinnedIds: [],
          recentlyClosedIds: [
            'deleted',
            'a',
            'b',
          ],
        },
        ['a', 'b'],
        ['a'],
      ),
    ).toBe('b')
  })

  it('removes reopened files from closed history', () => {
    expect(
      recordOpenedTab(
        {
          pinnedIds: [],
          recentlyClosedIds: [
            'a',
            'b',
          ],
        },
        'a',
      ).recentlyClosedIds,
    ).toEqual(['b'])
  })

  it('removes metadata belonging to deleted files', () => {
    expect(
      removeDeletedTabs(
        {
          pinnedIds: ['a'],
          recentlyClosedIds: [
            'b',
            'c',
          ],
        },
        new Set(['a', 'b']),
      ),
    ).toEqual({
      pinnedIds: [],
      recentlyClosedIds: ['c'],
    })
  })

  it('cleans tab metadata when deleting a project', () => {
    const storage =
      memoryStorage()

    saveEditorTabs(
      storage,
      'user',
      'project',
      {
        pinnedIds: ['a'],
        recentlyClosedIds: ['b'],
      },
    )

    removeProjectSession(
      storage,
      'user',
      'project',
    )

    expect(
      storage.getItem(
        editorTabsKey(
          'user',
          'project',
        ),
      ),
    ).toBeNull()
  })
})

describe('Advanced tab operations', () => {
  it('protects pinned files during bulk closing', () => {
    const tabs = [
      'pinned',
      'a',
      'b',
      'c',
    ]

    expect(
      getClosableTabs(
        tabs,
        ['pinned'],
        'all',
      ),
    ).toEqual(['a', 'b', 'c'])

    expect(
      getClosableTabs(
        tabs,
        ['pinned'],
        'others',
        'b',
      ),
    ).toEqual(['a', 'c'])

    expect(
      getClosableTabs(
        tabs,
        ['pinned'],
        'right',
        'b',
      ),
    ).toEqual(['c'])
  })

  it('selects a surviving neighboring tab', () => {
    const tabs = ['a', 'b', 'c']

    expect(
      getActiveAfterClose(
        tabs,
        'b',
        new Set(['b']),
      ),
    ).toBe('c')

    expect(
      getActiveAfterClose(
        tabs,
        'c',
        new Set(['c']),
      ),
    ).toBe('b')

    expect(
      getActiveAfterClose(
        tabs,
        'b',
        new Set(['a', 'c']),
      ),
    ).toBe('b')

    expect(
      getActiveAfterClose(
        tabs,
        'a',
        new Set(tabs),
      ),
    ).toBeNull()
  })

  it('reorders tabs within the same pin group', () => {
    expect(
      moveEditorTab(
        ['a', 'b', 'c'],
        [],
        'c',
        'a',
        'before',
      ),
    ).toEqual(['c', 'a', 'b'])

    expect(
      moveEditorTab(
        ['a', 'b', 'c'],
        [],
        'a',
        'c',
        'after',
      ),
    ).toEqual(['b', 'c', 'a'])

    expect(
      moveEditorTab(
        ['a', 'b', 'c'],
        ['a', 'b'],
        'b',
        'a',
        'before',
      ),
    ).toEqual(['b', 'a', 'c'])
  })

  it('rejects invalid or cross-group reordering', () => {
    const tabs = ['a', 'b', 'c']

    expect(
      moveEditorTab(
        tabs,
        ['a'],
        'c',
        'a',
        'before',
      ),
    ).toEqual(tabs)

    expect(
      moveEditorTab(
        tabs,
        [],
        'missing',
        'a',
        'before',
      ),
    ).toEqual(tabs)
  })
})

describe('Editor line navigation', () => {
  it('parses line and line-column positions', () => {
    expect(
      parseEditorPosition('42', 100),
    ).toEqual({
      lineNumber: 42,
      column: 1,
    })

    expect(
      parseEditorPosition('42:8', 100),
    ).toEqual({
      lineNumber: 42,
      column: 8,
    })
  })

  it('rejects invalid editor coordinates', () => {
    for (const value of [
      '',
      '0',
      '-1',
      '101',
      'abc',
      '42:0',
      '42:-1',
    ]) {
      expect(() =>
        parseEditorPosition(
          value,
          100,
        ),
      ).toThrow()
    }
  })

  it('finds every ancestor of a nested file', () => {
    const nodes: WorkspaceNode[] = [
      {
        id: 'research',
        name: 'research',
        parentId: null,
        kind: 'folder',
      },
      {
        id: 'models',
        name: 'models',
        parentId: 'research',
        kind: 'folder',
      },
      {
        id: 'pricing',
        name: 'pricing.py',
        parentId: 'models',
        kind: 'file',
        content: '',
      },
    ]

    expect(
      getAncestorFolderIds(
        nodes,
        'pricing',
      ),
    ).toEqual([
      'models',
      'research',
    ])
  })

  it('supports advanced navigation shortcuts', () => {
    const base = {
      ctrlKey: false,
      metaKey: false,
      altKey: false,
      shiftKey: false,
    }

    expect(
      resolveWorkbenchShortcut({
        ...base,
        key: 'g',
        altKey: true,
      }),
    ).toBe('go-to-line')

    expect(
      resolveWorkbenchShortcut({
        ...base,
        key: 'g',
        ctrlKey: true,
      }),
    ).toBe('go-to-line')

    expect(
      resolveWorkbenchShortcut({
        ...base,
        key: 'E',
        altKey: true,
        shiftKey: true,
      }),
    ).toBe('reveal-file')

    expect(
      resolveWorkbenchShortcut({
        ...base,
        key: 'R',
        altKey: true,
        shiftKey: true,
      }),
    ).toBe('reopen-tab')
  })
})

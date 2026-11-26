
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  activateEditorGroup,
  closeGroupTabs,
  editorGroupsKey,
  initialEditorGroups,
  loadEditorGroups,
  mergeEditorGroup,
  moveGroupTab,
  normalizeEditorGroups,
  openGroupFile,
  pinGroupTab,
  removeGroupFiles,
  saveEditorGroups,
  splitEditorGroup,
} from '../types/editorGroups'

import { removeProjectSession } from '../types/session'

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

const base = () =>
  initialEditorGroups(
    ['main', 'signals'],
    'main',
  )

const divided = () =>
  splitEditorGroup(
    base(),
    'primary',
    'right',
  )

describe('Editor group operations', () => {
  it('migrates an existing single-editor session', () => {
    const state = initialEditorGroups(
      ['main', 'signals'],
      'signals',
      {
        pinnedIds: ['signals'],
        recentlyClosedIds: ['analysis'],
      },
    )

    expect(state.groups).toHaveLength(1)

    expect(state.groups[0].tabs)
      .toEqual(['signals', 'main'])

    expect(state.groups[0].activeFileId)
      .toBe('signals')

    expect(state.groups[0].meta.recentlyClosedIds)
      .toEqual(['analysis'])
  })

  it('splits the current file into another editor group', () => {
    const state = divided()

    expect(state.groups).toHaveLength(2)
    expect(state.direction).toBe('right')
    expect(state.ratio).toBe(50)

    expect(state.groups[0].activeFileId)
      .toBe('main')

    expect(state.groups[1].activeFileId)
      .toBe('main')

    expect(state.activeGroupId)
      .toBe('secondary')
  })

  it('supports vertical splitting', () => {
    const state = splitEditorGroup(
      base(),
      'primary',
      'down',
    )

    expect(state.direction).toBe('down')
    expect(state.groups).toHaveLength(2)
  })

  it('changes orientation without creating a third group', () => {
    const state = splitEditorGroup(
      divided(),
      'primary',
      'down',
    )

    expect(state.groups).toHaveLength(2)
    expect(state.direction).toBe('down')
  })

  it('opens files independently in each group', () => {
    const state = openGroupFile(
      divided(),
      'secondary',
      'analysis',
    )

    expect(state.groups[0].tabs)
      .toEqual(['main', 'signals'])

    expect(state.groups[1].tabs)
      .toEqual(['main', 'analysis'])
  })

  it('does not duplicate tabs within a group', () => {
    const state = openGroupFile(
      divided(),
      'secondary',
      'main',
    )

    expect(state.groups[1].tabs)
      .toEqual(['main'])
  })

  it('reorders tabs within an editor group', () => {
    const state = moveGroupTab(
      base(),
      'primary',
      'primary',
      'signals',
      'main',
      'before',
    )

    expect(state.groups[0].tabs)
      .toEqual(['signals', 'main'])
  })

  it('moves tabs between groups', () => {
    const state = moveGroupTab(
      divided(),
      'primary',
      'secondary',
      'signals',
    )

    expect(state.groups[0].tabs)
      .toEqual(['main'])

    expect(state.groups[1].tabs)
      .toEqual(['main', 'signals'])

    expect(state.groups[1].activeFileId)
      .toBe('signals')

    expect(state.groups[0].meta.recentlyClosedIds)
      .toEqual([])
  })

  it('merges an already-open target tab instead of duplicating it', () => {
    const state = moveGroupTab(
      divided(),
      'primary',
      'secondary',
      'main',
    )

    expect(state.groups[0].tabs)
      .toEqual(['signals'])

    expect(state.groups[1].tabs)
      .toEqual(['main'])
  })

  it('preserves pinning when moving a tab between groups', () => {
    const pinned = pinGroupTab(
      divided(),
      'primary',
      'signals',
    )

    const state = moveGroupTab(
      pinned,
      'primary',
      'secondary',
      'signals',
    )

    expect(state.groups[0].meta.pinnedIds)
      .toEqual([])

    expect(state.groups[1].meta.pinnedIds)
      .toEqual(['signals'])

    expect(state.groups[1].tabs)
      .toEqual(['signals', 'main'])
  })

  it('closes an editor view without closing its other-group view', () => {
    const state = closeGroupTabs(
      divided(),
      'primary',
      ['main'],
    )

    expect(state.groups[0].tabs)
      .toEqual(['signals'])

    expect(state.groups[1].tabs)
      .toEqual(['main'])

    expect(state.groups[0].meta.recentlyClosedIds)
      .toEqual(['main'])

    expect(state.groups[1].meta.recentlyClosedIds)
      .toEqual([])
  })

  it('merges tabs and preserves the surviving group identity', () => {
    const state = mergeEditorGroup(
      divided(),
      'primary',
    )

    expect(state.groups).toHaveLength(1)
    expect(state.groups[0].id).toBe('secondary')

    expect(state.groups[0].tabs)
      .toEqual(['main', 'signals'])

    expect(state.activeGroupId)
      .toBe('secondary')
  })

  it('deletes file references from every group', () => {
    const state = removeGroupFiles(
      divided(),
      new Set(['main']),
    )

    expect(state.groups[0].tabs)
      .toEqual(['signals'])

    expect(state.groups[1].tabs)
      .toEqual([])

    expect(state.groups[1].activeFileId)
      .toBeNull()
  })

  it('activates the requested editor group', () => {
    const state = activateEditorGroup(
      divided(),
      'primary',
    )

    expect(state.activeGroupId)
      .toBe('primary')
  })
})

describe('Editor group persistence', () => {
  it('normalizes invalid tabs and split dimensions', () => {
    const state = normalizeEditorGroups(
      {
        groups: [
          {
            id: 'primary',
            tabs: ['main', 'deleted', 'main'],
            activeFileId: 'deleted',
            meta: {
              pinnedIds: ['deleted'],
              recentlyClosedIds: [],
            },
          },
        ],
        activeGroupId: 'secondary',
        direction: 'down',
        ratio: 150,
      },
      ['main'],
      base(),
    )

    expect(state.groups[0].tabs)
      .toEqual(['main'])

    expect(state.groups[0].activeFileId)
      .toBe('main')

    expect(state.activeGroupId)
      .toBe('primary')

    expect(state.groups[0].meta.pinnedIds)
      .toEqual([])

    expect(state.ratio).toBe(80)
  })

  it('persists layouts independently by user and project', () => {
    const storage = memoryStorage()

    const state = {
      ...divided(),
      ratio: 35,
    }

    expect(
      saveEditorGroups(
        storage,
        'user-1',
        'project-1',
        state,
      ),
    ).toBe(true)

    expect(
      loadEditorGroups(
        storage,
        'user-1',
        'project-1',
        ['main', 'signals'],
        base(),
      ),
    ).toEqual(state)

    expect(
      loadEditorGroups(
        storage,
        'user-1',
        'project-2',
        ['main', 'signals'],
        base(),
      ),
    ).toEqual(base())

    expect(
      loadEditorGroups(
        storage,
        'user-2',
        'project-1',
        ['main', 'signals'],
        base(),
      ),
    ).toEqual(base())
  })

  it('recovers from malformed storage', () => {
    const storage = memoryStorage()

    storage.setItem(
      editorGroupsKey('user', 'project'),
      '{invalid',
    )

    expect(
      loadEditorGroups(
        storage,
        'user',
        'project',
        ['main', 'signals'],
        base(),
      ),
    ).toEqual(base())
  })

  it('removes group metadata when a project is deleted', () => {
    const storage = memoryStorage()

    saveEditorGroups(
      storage,
      'user',
      'project',
      divided(),
    )

    removeProjectSession(
      storage,
      'user',
      'project',
    )

    expect(
      storage.getItem(
        editorGroupsKey('user', 'project'),
      ),
    ).toBeNull()
  })
})

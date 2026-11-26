
import {
  emptyTabState,
  getActiveAfterClose,
  moveEditorTab,
  normalizeTabState,
  orderEditorTabs,
  recordClosedTabs,
  recordOpenedTab,
  removeDeletedTabs,
  togglePinnedTab,
} from './editorTabs'

import type {
  DropSide,
  EditorTabState,
} from './editorTabs'

export type GroupId = 'primary' | 'secondary'
export type SplitDirection = 'right' | 'down'

export type EditorGroup = {
  id: GroupId
  tabs: string[]
  activeFileId: string | null
  meta: EditorTabState
}

export type EditorGroupsState = {
  groups: EditorGroup[]
  activeGroupId: GroupId
  direction: SplitDirection
  ratio: number
}

type StorageService = Pick<Storage, 'getItem' | 'setItem'>

export function editorGroupsKey(
  ownerId: string,
  projectId: string,
) {
  return `quantdesk.research.groups.v1:${ownerId}:${projectId}`
}

export function initialEditorGroups(
  tabs: string[],
  activeFileId: string | null,
  meta = emptyTabState(),
): EditorGroupsState {
  return {
    groups: [
      {
        id: 'primary',
        tabs: orderEditorTabs(tabs, meta.pinnedIds),
        activeFileId,
        meta,
      },
    ],
    activeGroupId: 'primary',
    direction: 'right',
    ratio: 50,
  }
}

export function normalizeEditorGroups(
  value: unknown,
  fileIds: string[],
  fallback: EditorGroupsState,
): EditorGroupsState {
  if (
    !value ||
    typeof value !== 'object' ||
    Array.isArray(value)
  ) {
    return fallback
  }

  const raw = value as Record<string, unknown>

  if (
    !Array.isArray(raw.groups) ||
    raw.groups.length < 1 ||
    raw.groups.length > 2
  ) {
    return fallback
  }

  const allowed = new Set(fileIds)
  const groupIds = new Set<GroupId>()
  const groups: EditorGroup[] = []

  for (const item of raw.groups) {
    if (
      !item ||
      typeof item !== 'object' ||
      (item.id !== 'primary' &&
        item.id !== 'secondary') ||
      groupIds.has(item.id) ||
      !Array.isArray(item.tabs)
    ) {
      return fallback
    }

    const tabs: string[] = [
      ...new Set<string>(
        item.tabs.filter(
          (id: unknown): id is string =>
            typeof id === 'string' &&
            allowed.has(id),
        ),
      ),
    ]

    const meta = normalizeTabState(
      item.meta,
      fileIds,
      tabs,
    )

    const ordered = orderEditorTabs(
      tabs,
      meta.pinnedIds,
    )

    const activeFileId =
      typeof item.activeFileId === 'string' &&
      ordered.includes(item.activeFileId)
        ? item.activeFileId
        : ordered.at(-1) ?? null

    groups.push({
      id: item.id,
      tabs: ordered,
      activeFileId,
      meta,
    })

    groupIds.add(item.id)
  }

  const activeGroupId =
    raw.activeGroupId === 'primary' ||
    raw.activeGroupId === 'secondary'
      ? raw.activeGroupId
      : groups[0].id

  return {
    groups,

    activeGroupId: groupIds.has(activeGroupId)
      ? activeGroupId
      : groups[0].id,

    direction:
      raw.direction === 'down'
        ? 'down'
        : 'right',

    ratio:
      typeof raw.ratio === 'number' &&
      Number.isFinite(raw.ratio)
        ? Math.min(80, Math.max(20, raw.ratio))
        : 50,
  }
}

export function loadEditorGroups(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  fileIds: string[],
  fallback: EditorGroupsState,
): EditorGroupsState {
  try {
    const raw = storage.getItem(
      editorGroupsKey(ownerId, projectId),
    )

    if (!raw) return fallback

    const parsed = JSON.parse(raw)

    if (parsed?.version !== 1) {
      return fallback
    }

    return normalizeEditorGroups(
      parsed.state,
      fileIds,
      fallback,
    )
  } catch {
    return fallback
  }
}

export function saveEditorGroups(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  state: EditorGroupsState,
): boolean {
  try {
    storage.setItem(
      editorGroupsKey(ownerId, projectId),
      JSON.stringify({
        version: 1,
        state,
      }),
    )

    return true
  } catch {
    return false
  }
}

export function updateEditorGroup(
  state: EditorGroupsState,
  groupId: GroupId,
  update: (group: EditorGroup) => EditorGroup,
): EditorGroupsState {
  return {
    ...state,
    groups: state.groups.map((group) =>
      group.id === groupId
        ? update(group)
        : group,
    ),
  }
}

export function activateEditorGroup(
  state: EditorGroupsState,
  groupId: GroupId,
): EditorGroupsState {
  if (
    state.activeGroupId === groupId ||
    !state.groups.some(
      (group) => group.id === groupId,
    )
  ) {
    return state
  }

  return {
    ...state,
    activeGroupId: groupId,
  }
}

export function openGroupFile(
  state: EditorGroupsState,
  groupId: GroupId,
  fileId: string,
): EditorGroupsState {
  return activateEditorGroup(
    updateEditorGroup(
      state,
      groupId,
      (group) => ({
        ...group,

        tabs: orderEditorTabs(
          [...group.tabs, fileId],
          group.meta.pinnedIds,
        ),

        activeFileId: fileId,

        meta: recordOpenedTab(
          group.meta,
          fileId,
        ),
      }),
    ),
    groupId,
  )
}

export function closeGroupTabs(
  state: EditorGroupsState,
  groupId: GroupId,
  ids: string[],
): EditorGroupsState {
  return updateEditorGroup(
    state,
    groupId,
    (group) => {
      const closing = group.tabs.filter(
        (id) => ids.includes(id),
      )

      if (closing.length === 0) {
        return group
      }

      const closed = new Set(closing)

      const history = [
        ...(
          group.activeFileId &&
          closed.has(group.activeFileId)
            ? [group.activeFileId]
            : []
        ),
        ...closing
          .filter((id) => id !== group.activeFileId)
          .reverse(),
      ]

      return {
        ...group,

        tabs: group.tabs.filter(
          (id) => !closed.has(id),
        ),

        activeFileId: getActiveAfterClose(
          group.tabs,
          group.activeFileId,
          closed,
        ),

        meta: recordClosedTabs(
          group.meta,
          history,
        ),
      }
    },
  )
}

export function pinGroupTab(
  state: EditorGroupsState,
  groupId: GroupId,
  fileId: string,
): EditorGroupsState {
  return updateEditorGroup(
    state,
    groupId,
    (group) => {
      if (!group.tabs.includes(fileId)) {
        return group
      }

      const meta = togglePinnedTab(
        group.meta,
        fileId,
      )

      return {
        ...group,
        meta,
        tabs: orderEditorTabs(
          group.tabs,
          meta.pinnedIds,
        ),
      }
    },
  )
}

export function splitEditorGroup(
  state: EditorGroupsState,
  sourceId: GroupId,
  direction: SplitDirection,
  fileId?: string | null,
): EditorGroupsState {
  const source = state.groups.find(
    (group) => group.id === sourceId,
  )

  if (!source) return state

  const selectedFile =
    fileId === undefined
      ? source.activeFileId
      : fileId

  const existing = state.groups.find(
    (group) => group.id !== sourceId,
  )

  // An existing split changes orientation
  // instead of creating a third group.

  if (existing) {
    const next = {
      ...state,
      direction,
      activeGroupId: existing.id,
    }

    return selectedFile
      ? openGroupFile(
          next,
          existing.id,
          selectedFile,
        )
      : next
  }

  const newId: GroupId =
    sourceId === 'primary'
      ? 'secondary'
      : 'primary'

  return {
    ...state,
    direction,
    ratio: 50,
    activeGroupId: newId,

    groups: [
      ...state.groups,
      {
        id: newId,
        tabs: selectedFile ? [selectedFile] : [],
        activeFileId: selectedFile,
        meta: emptyTabState(),
      },
    ],
  }
}

export function moveGroupTab(
  state: EditorGroupsState,
  sourceId: GroupId,
  targetId: GroupId,
  fileId: string,
  targetFileId?: string,
  side: DropSide = 'after',
): EditorGroupsState {
  const source = state.groups.find(
    (group) => group.id === sourceId,
  )

  const target = state.groups.find(
    (group) => group.id === targetId,
  )

  if (
    !source ||
    !target ||
    !source.tabs.includes(fileId)
  ) {
    return state
  }

  if (sourceId === targetId) {
    if (!targetFileId) return state

    return updateEditorGroup(
      state,
      sourceId,
      (group) => ({
        ...group,

        tabs: moveEditorTab(
          group.tabs,
          group.meta.pinnedIds,
          fileId,
          targetFileId,
          side,
        ),
      }),
    )
  }

  const wasPinned =
    source.meta.pinnedIds.includes(fileId)

  // Moving is not closing: do not create
  // a recently closed entry in the source.

  let next = updateEditorGroup(
    state,
    sourceId,
    (group) => ({
      ...group,

      tabs: group.tabs.filter(
        (id) => id !== fileId,
      ),

      activeFileId: getActiveAfterClose(
        group.tabs,
        group.activeFileId,
        new Set([fileId]),
      ),

      meta: removeDeletedTabs(
        group.meta,
        new Set([fileId]),
      ),
    }),
  )

  next = openGroupFile(
    next,
    targetId,
    fileId,
  )

  return updateEditorGroup(
    next,
    targetId,
    (group) => {
      const meta =
        wasPinned &&
        !group.meta.pinnedIds.includes(fileId)
          ? togglePinnedTab(group.meta, fileId)
          : group.meta

      const ordered = orderEditorTabs(
        group.tabs,
        meta.pinnedIds,
      )

      return {
        ...group,
        meta,

        tabs: targetFileId
          ? moveEditorTab(
              ordered,
              meta.pinnedIds,
              fileId,
              targetFileId,
              side,
            )
          : ordered,
      }
    },
  )
}

export function mergeEditorGroup(
  state: EditorGroupsState,
  closingId: GroupId,
): EditorGroupsState {
  if (state.groups.length !== 2) {
    return state
  }

  const closing = state.groups.find(
    (group) => group.id === closingId,
  )

  const survivor = state.groups.find(
    (group) => group.id !== closingId,
  )

  if (!closing || !survivor) {
    return state
  }

  const pinnedIds = [
    ...new Set([
      ...survivor.meta.pinnedIds,
      ...closing.meta.pinnedIds,
    ]),
  ]

  const tabs = orderEditorTabs(
    [...survivor.tabs, ...closing.tabs],
    pinnedIds,
  )

  const opened = new Set(tabs)

  const recentlyClosedIds = [
    ...new Set([
      ...survivor.meta.recentlyClosedIds,
      ...closing.meta.recentlyClosedIds,
    ]),
  ]
    .filter((id) => !opened.has(id))
    .slice(0, 30)

  return {
    ...state,

    activeGroupId: survivor.id,
    ratio: 50,

    groups: [
      {
        ...survivor,

        tabs,

        activeFileId:
          survivor.activeFileId ??
          closing.activeFileId ??
          tabs[0] ??
          null,

        meta: {
          pinnedIds,
          recentlyClosedIds,
        },
      },
    ],
  }
}

export function removeGroupFiles(
  state: EditorGroupsState,
  deletedIds: Set<string>,
): EditorGroupsState {
  return {
    ...state,

    groups: state.groups.map((group) => ({
      ...group,

      tabs: group.tabs.filter(
        (id) => !deletedIds.has(id),
      ),

      activeFileId: getActiveAfterClose(
        group.tabs,
        group.activeFileId,
        deletedIds,
      ),

      meta: removeDeletedTabs(
        group.meta,
        deletedIds,
      ),
    })),
  }
}

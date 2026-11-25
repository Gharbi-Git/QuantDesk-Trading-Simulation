
import type { WorkspaceNode } from './workspace'

export type EditorTabState = {
  pinnedIds: string[]
  recentlyClosedIds: string[]
}

export type EditorPosition = {
  lineNumber: number
  column: number
}

export type EditorNavigation = EditorPosition & {
  fileId: string
}

export type EditorCursor = EditorPosition & {
  fileId: string
}

export type DropSide = 'before' | 'after'

type StorageService = Pick<
  Storage,
  'getItem' | 'setItem'
>

const MAX_RECENTLY_CLOSED = 30

export function editorTabsKey(
  ownerId: string,
  projectId: string,
): string {
  return `quantdesk.research.tabs.v1:${ownerId}:${projectId}`
}

export function emptyTabState(): EditorTabState {
  return {
    pinnedIds: [],
    recentlyClosedIds: [],
  }
}

function uniqueValidIds(
  value: unknown,
  allowedIds: Set<string>,
): string[] {
  if (!Array.isArray(value)) {
    return []
  }

  return [
    ...new Set(
      value.filter(
        (id): id is string =>
          typeof id === 'string' &&
          allowedIds.has(id),
      ),
    ),
  ]
}

export function normalizeTabState(
  value: unknown,
  fileIds: string[],
  openTabs: string[],
): EditorTabState {
  if (
    !value ||
    typeof value !== 'object' ||
    Array.isArray(value)
  ) {
    return emptyTabState()
  }

  const raw =
    value as Record<string, unknown>

  const validFiles = new Set(fileIds)

  const validOpenTabs = new Set(
    openTabs.filter(
      (id) => validFiles.has(id),
    ),
  )

  return {
    pinnedIds: uniqueValidIds(
      raw.pinnedIds,
      validOpenTabs,
    ),

    recentlyClosedIds: uniqueValidIds(
      raw.recentlyClosedIds,
      validFiles,
    )
      .filter(
        (id) => !validOpenTabs.has(id),
      )
      .slice(0, MAX_RECENTLY_CLOSED),
  }
}

export function loadEditorTabs(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  fileIds: string[],
  openTabs: string[],
): EditorTabState {
  try {
    const raw = storage.getItem(
      editorTabsKey(ownerId, projectId),
    )

    if (!raw) {
      return emptyTabState()
    }

    const parsed = JSON.parse(raw)

    if (parsed?.version !== 1) {
      return emptyTabState()
    }

    return normalizeTabState(
      parsed.state,
      fileIds,
      openTabs,
    )
  } catch {
    return emptyTabState()
  }
}

export function saveEditorTabs(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  state: EditorTabState,
): boolean {
  try {
    storage.setItem(
      editorTabsKey(ownerId, projectId),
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

// Pinned tabs always appear first.
// Preserve order within each group.

export function orderEditorTabs(
  tabs: string[],
  pinnedIds: string[],
): string[] {
  const uniqueTabs = [...new Set(tabs)]
  const pinned = new Set(pinnedIds)

  return [
    ...uniqueTabs.filter(
      (id) => pinned.has(id),
    ),

    ...uniqueTabs.filter(
      (id) => !pinned.has(id),
    ),
  ]
}

export function togglePinnedTab(
  state: EditorTabState,
  id: string,
): EditorTabState {
  const pinnedIds =
    state.pinnedIds.includes(id)
      ? state.pinnedIds.filter(
          (item) => item !== id,
        )
      : [...state.pinnedIds, id]

  return {
    ...state,
    pinnedIds,
  }
}

// Closed tabs are stored newest first.

export function recordClosedTabs(
  state: EditorTabState,
  closedIds: string[],
): EditorTabState {
  const closed = new Set(closedIds)

  return {
    pinnedIds: state.pinnedIds.filter(
      (id) => !closed.has(id),
    ),

    recentlyClosedIds: [
      ...new Set([
        ...closedIds,
        ...state.recentlyClosedIds,
      ]),
    ].slice(0, MAX_RECENTLY_CLOSED),
  }
}

export function recordOpenedTab(
  state: EditorTabState,
  id: string,
): EditorTabState {
  if (
    !state.recentlyClosedIds.includes(id)
  ) {
    return state
  }

  return {
    ...state,

    recentlyClosedIds:
      state.recentlyClosedIds.filter(
        (item) => item !== id,
      ),
  }
}

export function removeDeletedTabs(
  state: EditorTabState,
  deletedIds: Set<string>,
): EditorTabState {
  return {
    pinnedIds: state.pinnedIds.filter(
      (id) => !deletedIds.has(id),
    ),

    recentlyClosedIds:
      state.recentlyClosedIds.filter(
        (id) => !deletedIds.has(id),
      ),
  }
}

export function getReopenCandidate(
  state: EditorTabState,
  fileIds: string[],
  openTabs: string[],
): string | null {
  const validFiles = new Set(fileIds)
  const opened = new Set(openTabs)

  return state.recentlyClosedIds.find(
    (id) =>
      validFiles.has(id) &&
      !opened.has(id),
  ) ?? null
}

// Bulk close operations preserve pinned tabs.

export function getClosableTabs(
  tabs: string[],
  pinnedIds: string[],
  mode: 'all' | 'others' | 'right',
  referenceId?: string,
): string[] {
  const ordered = orderEditorTabs(
    tabs,
    pinnedIds,
  )

  const pinned = new Set(pinnedIds)

  if (mode === 'all') {
    return ordered.filter(
      (id) => !pinned.has(id),
    )
  }

  if (
    !referenceId ||
    !ordered.includes(referenceId)
  ) {
    return []
  }

  if (mode === 'others') {
    return ordered.filter(
      (id) =>
        id !== referenceId &&
        !pinned.has(id),
    )
  }

  const index =
    ordered.indexOf(referenceId)

  return ordered
    .slice(index + 1)
    .filter((id) => !pinned.has(id))
}

// When the active tab is closed,
// prefer its next surviving neighbor.

export function getActiveAfterClose(
  tabs: string[],
  activeId: string | null,
  closedIds: Set<string>,
): string | null {
  const remaining = tabs.filter(
    (id) => !closedIds.has(id),
  )

  if (remaining.length === 0) {
    return null
  }

  if (
    activeId &&
    remaining.includes(activeId)
  ) {
    return activeId
  }

  const index = activeId
    ? tabs.indexOf(activeId)
    : -1

  if (index < 0) {
    return remaining[0]
  }

  for (
    let next = index + 1;
    next < tabs.length;
    next++
  ) {
    if (!closedIds.has(tabs[next])) {
      return tabs[next]
    }
  }

  for (
    let previous = index - 1;
    previous >= 0;
    previous--
  ) {
    if (!closedIds.has(tabs[previous])) {
      return tabs[previous]
    }
  }

  return remaining[0]
}

// Drag-and-drop is restricted to the same
// pin group. Pin or unpin explicitly to
// move a tab between groups.

export function moveEditorTab(
  tabs: string[],
  pinnedIds: string[],
  sourceId: string,
  targetId: string,
  side: DropSide,
): string[] {
  const ordered = orderEditorTabs(
    tabs,
    pinnedIds,
  )

  if (
    sourceId === targetId ||
    !ordered.includes(sourceId) ||
    !ordered.includes(targetId)
  ) {
    return ordered
  }

  const pinned = new Set(pinnedIds)

  if (
    pinned.has(sourceId) !==
    pinned.has(targetId)
  ) {
    return ordered
  }

  const remaining = ordered.filter(
    (id) => id !== sourceId,
  )

  const targetIndex =
    remaining.indexOf(targetId)

  const insertionIndex =
    targetIndex + (side === 'after' ? 1 : 0)

  remaining.splice(
    insertionIndex,
    0,
    sourceId,
  )

  return remaining
}

// Accept either a line number or line:column.

export function parseEditorPosition(
  value: string,
  lineCount: number,
): EditorPosition {
  const match =
    /^(\d+)(?::(\d+))?$/.exec(
      value.trim(),
    )

  if (!match) {
    throw new Error(
      'Enter a line number or line:column.',
    )
  }

  const lineNumber = Number(match[1])
  const column = Number(match[2] ?? '1')

  if (
    !Number.isSafeInteger(lineNumber) ||
    lineNumber < 1 ||
    lineNumber > lineCount
  ) {
    throw new Error(
      `Line must be between 1 and ${lineCount}.`,
    )
  }

  if (
    !Number.isSafeInteger(column) ||
    column < 1
  ) {
    throw new Error(
      'Column must be a positive integer.',
    )
  }

  return {
    lineNumber,
    column,
  }
}

// Obtain the complete ancestor folder chain.

export function getAncestorFolderIds(
  nodes: WorkspaceNode[],
  nodeId: string,
): string[] {
  const ancestors = new Set<string>()

  let parentId =
    nodes.find(
      (node) => node.id === nodeId,
    )?.parentId ?? null

  while (
    parentId &&
    !ancestors.has(parentId)
  ) {
    const parent = nodes.find(
      (node) => node.id === parentId,
    )

    if (
      !parent ||
      parent.kind !== 'folder'
    ) {
      break
    }

    ancestors.add(parentId)

    parentId = parent.parentId
  }

  return [...ancestors]
}


import { normalizeBottomPanel } from './bottomPanel'
import { normalizeWorkbenchActivity } from './libraryManager'
import type { WorkbenchActivity } from './libraryManager'
import type { BottomPanel } from './bottomPanel'

import { isFile } from './workspace'
import type { WorkspaceNode } from './workspace'
import { editorTabsKey } from './editorTabs'
import { editorGroupsKey } from './editorGroups'

import {
  loadProjects,
  readProjectNodes,
  workspaceKey,
} from './projects'

import type { ResearchProject } from './projects'

type StorageService = Pick<
  Storage,
  'getItem' | 'setItem' | 'removeItem'
>

export type WorkbenchSession = {
  openTabs: string[]
  activeFileId: string | null
  activity: WorkbenchActivity
  expandedFolderIds: string[]
  rootExpanded: boolean
  sidebarVisible: boolean
  outputVisible: boolean
  activeBottomPanel: BottomPanel
  sidebarWidth: number
  outputHeight: number
}

export type EditorView = {
  lineNumber: number
  column: number
  scrollTop: number
  scrollLeft: number
}

export type ProjectActivity = {
  lastOpenedAt: string | null
  lastModifiedAt: string | null
}

export function sessionKey(
  ownerId: string,
  projectId: string,
): string {
  return `quantdesk.research.session.v1:${ownerId}:${projectId}`
}

export function editorViewsKey(
  ownerId: string,
  projectId: string,
): string {
  return `quantdesk.research.views.v1:${ownerId}:${projectId}`
}

export function recentProjectKey(
  ownerId: string,
  projectId: string,
): string {
  return `quantdesk.research.opened.v1:${ownerId}:${projectId}`
}

export function activeProjectKey(
  ownerId: string,
): string {
  return `quantdesk.research.active.v1:${ownerId}`
}

function readObject(
  storage: StorageService,
  key: string,
): Record<string, unknown> {
  try {
    const raw = storage.getItem(key)

    if (!raw) return {}

    const parsed = JSON.parse(raw)

    if (
      !parsed ||
      typeof parsed !== 'object' ||
      Array.isArray(parsed)
    ) {
      return {}
    }

    return parsed as Record<string, unknown>
  } catch {
    return {}
  }
}

function boundedNumber(
  value: unknown,
  fallback: number,
  min: number,
  max: number,
): number {
  if (
    typeof value !== 'number' ||
    !Number.isFinite(value)
  ) {
    return fallback
  }

  return Math.min(
    max,
    Math.max(min, Math.round(value)),
  )
}

function booleanOr(
  value: unknown,
  fallback: boolean,
): boolean {
  return typeof value === 'boolean'
    ? value
    : fallback
}

function validIds(
  value: unknown,
  allowed: Set<string>,
): string[] {
  if (!Array.isArray(value)) return []

  return [...new Set(
    value.filter(
      (id): id is string =>
        typeof id === 'string' &&
        allowed.has(id),
    ),
  )]
}

export function defaultSession(
  nodes: WorkspaceNode[],
): WorkbenchSession {
  const firstFile = nodes.find(isFile)

  return {
    openTabs: firstFile ? [firstFile.id] : [],
    activeFileId: firstFile?.id ?? null,
    activity: 'explorer',
    expandedFolderIds: [],
    rootExpanded: true,
    sidebarVisible: true,
    outputVisible: true,
    activeBottomPanel: 'output',
    sidebarWidth: 240,
    outputHeight: 190,
  }
}

export function normalizeSession(
  value: unknown,
  nodes: WorkspaceNode[],
): WorkbenchSession {
  const defaults = defaultSession(nodes)

  if (
    !value ||
    typeof value !== 'object' ||
    Array.isArray(value)
  ) {
    return defaults
  }

  const raw = value as Record<string, unknown>

  const fileIds = new Set(
    nodes.filter(isFile).map((node) => node.id),
  )

  const folderIds = new Set(
    nodes
      .filter((node) => node.kind === 'folder')
      .map((node) => node.id),
  )

  const openTabs = Array.isArray(raw.openTabs)
    ? validIds(raw.openTabs, fileIds)
    : defaults.openTabs

  const activeFileId =
    typeof raw.activeFileId === 'string' &&
    openTabs.includes(raw.activeFileId)
      ? raw.activeFileId
      : openTabs.at(-1) ?? null

  return {
    openTabs,
    activeFileId,

    activity: normalizeWorkbenchActivity(raw.activity),

    expandedFolderIds: validIds(
      raw.expandedFolderIds,
      folderIds,
    ),

    rootExpanded: booleanOr(
      raw.rootExpanded,
      true,
    ),

    sidebarVisible: booleanOr(
      raw.sidebarVisible,
      true,
    ),

    outputVisible: booleanOr(
      raw.outputVisible,
      true,
    ),

    activeBottomPanel: normalizeBottomPanel(raw.activeBottomPanel),

    sidebarWidth: boundedNumber(
      raw.sidebarWidth,
      240,
      170,
      480,
    ),

    outputHeight: boundedNumber(
      raw.outputHeight,
      190,
      100,
      440,
    ),
  }
}

export function loadSession(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  nodes: WorkspaceNode[],
): WorkbenchSession {
  const data = readObject(
    storage,
    sessionKey(ownerId, projectId),
  )

  if (data.version !== 1) {
    return defaultSession(nodes)
  }

  return normalizeSession(
    data.session,
    nodes,
  )
}

export function saveSession(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  session: WorkbenchSession,
): boolean {
  try {
    storage.setItem(
      sessionKey(ownerId, projectId),
      JSON.stringify({
        version: 1,
        session,
      }),
    )

    return true
  } catch {
    return false
  }
}

function normalizeEditorView(
  value: unknown,
): EditorView | null {
  if (
    !value ||
    typeof value !== 'object' ||
    Array.isArray(value)
  ) {
    return null
  }

  const raw = value as Record<string, unknown>

  const fields = [
    raw.lineNumber,
    raw.column,
    raw.scrollTop,
    raw.scrollLeft,
  ]

  if (
    fields.some(
      (field) =>
        typeof field !== 'number' ||
        !Number.isFinite(field),
    )
  ) {
    return null
  }

  return {
    lineNumber: boundedNumber(
      raw.lineNumber,
      1,
      1,
      Number.MAX_SAFE_INTEGER,
    ),

    column: boundedNumber(
      raw.column,
      1,
      1,
      Number.MAX_SAFE_INTEGER,
    ),

    scrollTop: Math.max(
      0,
      raw.scrollTop as number,
    ),

    scrollLeft: Math.max(
      0,
      raw.scrollLeft as number,
    ),
  }
}

export function loadEditorView(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  fileId: string,
): EditorView | null {
  const views = readObject(
    storage,
    editorViewsKey(ownerId, projectId),
  )

  if (
    !Object.prototype.hasOwnProperty.call(
      views,
      fileId,
    )
  ) {
    return null
  }

  return normalizeEditorView(views[fileId])
}

export function saveEditorView(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  fileId: string,
  view: EditorView,
): boolean {
  const normalized = normalizeEditorView(view)

  if (!normalized) return false

  try {
    const key = editorViewsKey(
      ownerId,
      projectId,
    )

    const views = readObject(storage, key)

    storage.setItem(
      key,
      JSON.stringify({
        ...views,
        [fileId]: normalized,
      }),
    )

    return true
  } catch {
    return false
  }
}

export function removeEditorViews(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  fileIds: Set<string>,
): void {
  const key = editorViewsKey(
    ownerId,
    projectId,
  )

  const views = readObject(storage, key)

  for (const id of fileIds) {
    delete views[id]
  }

  storage.setItem(
    key,
    JSON.stringify(views),
  )
}

function validDate(
  value: unknown,
): string | null {
  if (
    typeof value !== 'string' ||
    !Number.isFinite(Date.parse(value))
  ) {
    return null
  }

  return value
}

export function recordProjectOpened(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  openedAt = new Date().toISOString(),
): void {
  storage.setItem(
    recentProjectKey(ownerId, projectId),
    openedAt,
  )
}

export function getProjectActivity(
  storage: StorageService,
  ownerId: string,
  projectId: string,
): ProjectActivity {
  let lastOpenedAt: string | null = null

  try {
    lastOpenedAt = validDate(
      storage.getItem(
        recentProjectKey(ownerId, projectId),
      ),
    )
  } catch {
    // Recent-project data is optional.
  }

  const workspace = readObject(
    storage,
    workspaceKey(ownerId, projectId),
  )

  return {
    lastOpenedAt,
    lastModifiedAt: validDate(workspace.savedAt),
  }
}

export function sortRecentProjects(
  projects: ResearchProject[],
  storage: StorageService,
  ownerId: string,
): ResearchProject[] {
  const time = (value: string | null) =>
    value ? Date.parse(value) : 0

  return projects
    .map((project) => ({
      project,
      activity: getProjectActivity(
        storage,
        ownerId,
        project.id,
      ),
    }))
    .sort((a, b) =>
      time(b.activity.lastOpenedAt) -
      time(a.activity.lastOpenedAt) ||
      time(b.activity.lastModifiedAt) -
      time(a.activity.lastModifiedAt) ||
      a.project.name.localeCompare(b.project.name),
    )
    .map((entry) => entry.project)
}

export function rememberActiveProject(
  tabStorage: StorageService,
  ownerId: string,
  projectId: string | null,
): void {
  const key = activeProjectKey(ownerId)

  if (projectId) {
    tabStorage.setItem(key, projectId)
  } else {
    tabStorage.removeItem(key)
  }
}

export function restoreActiveProject(
  storage: StorageService,
  tabStorage: StorageService,
  ownerId: string,
): ResearchProject | null {
  try {
    const projectId = tabStorage.getItem(
      activeProjectKey(ownerId),
    )

    if (!projectId) return null

    const project = loadProjects(
      storage,
      ownerId,
    ).find(
      (item) => item.id === projectId,
    )

    if (!project) return null

    // Do not restore a project with invalid files.
    readProjectNodes(
      storage,
      ownerId,
      project,
    )

    return project
  } catch {
    return null
  }
}

export function removeProjectSession(
  storage: StorageService,
  ownerId: string,
  projectId: string,
): void {
  storage.removeItem(
    sessionKey(ownerId, projectId),
  )

  storage.removeItem(
    editorViewsKey(ownerId, projectId),
  )

  storage.removeItem(
    recentProjectKey(ownerId, projectId),
  )

  storage.removeItem(
    editorTabsKey(ownerId, projectId),
  )
  storage.removeItem(
  editorGroupsKey(ownerId, projectId),
)
}

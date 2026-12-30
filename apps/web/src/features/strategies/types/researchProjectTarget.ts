import {
  rememberActiveProject,
  restoreActiveProject,
} from './session'

import type {
  ResearchProject,
} from './projects'

import type {
  ResearchProjectResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Storage-aware research project targets
// ============================================================

export type LocalResearchProjectTarget = {
  storage: 'local'
  ownerId: string
  project: ResearchProject
}

export type ServerResearchProjectTarget = {
  storage: 'server'
  ownerId: string
  project: ResearchProjectResponse
}

export type ResearchProjectTarget =
  | LocalResearchProjectTarget
  | ServerResearchProjectTarget

/**
 * A server workspace can be reopened using only its ID.
 *
 * Project metadata and source must be retrieved
 * from the authenticated backend.
 */
export type ServerResearchProjectReference = {
  storage: 'server'
  ownerId: string
  projectId: string
}

export type ResearchStudioSelection =
  | LocalResearchProjectTarget
  | ServerResearchProjectReference

type StorageService = Pick<
  Storage,
  'getItem' | 'setItem' | 'removeItem'
>

const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

// ============================================================
// 2. Identifier validation
// ============================================================

function isServerProjectId(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && GUID_PATTERN.test(value)
    && value !== EMPTY_GUID
  )
}

// ============================================================
// 3. Target construction
// ============================================================

export function createLocalResearchTarget(
  ownerId: string,
  project: ResearchProject,
): LocalResearchProjectTarget {
  return {
    storage: 'local',
    ownerId,
    project,
  }
}

export function createServerResearchTarget(
  ownerId: string,
  project: ResearchProjectResponse,
): ServerResearchProjectTarget {
  return {
    storage: 'server',
    ownerId,
    project,
  }
}

export function createServerResearchReference(
  ownerId: string,
  projectId: string,
): ServerResearchProjectReference {
  if (!isServerProjectId(projectId)) {
    throw new Error(
      'Invalid server research project identifier.',
    )
  }

  return {
    storage: 'server',
    ownerId,
    projectId,
  }
}

// ============================================================
// 4. Account isolation
// ============================================================

export function resolveResearchTarget(
  ownerId: string | null,
  target: ResearchProjectTarget | null,
): ResearchProjectTarget | null {
  if (
    !ownerId
    || !target
    || target.ownerId !== ownerId
  ) {
    return null
  }

  return target
}

export function resolveResearchSelection(
  ownerId: string | null,
  selection: ResearchStudioSelection | null,
): ResearchStudioSelection | null {
  if (
    !ownerId
    || !selection
    || selection.ownerId !== ownerId
  ) {
    return null
  }

  if (
    selection.storage === 'server'
    && !isServerProjectId(selection.projectId)
  ) {
    return null
  }

  return selection
}

// ============================================================
// 5. Storage-specific workbench identity
// ============================================================

export function researchTargetKey(
  target: ResearchProjectTarget,
): string {
  return JSON.stringify([
    target.ownerId,
    target.storage,
    target.project.id,
  ])
}

export function researchSelectionKey(
  selection: ResearchStudioSelection,
): string {
  if (selection.storage === 'local') {
    return researchTargetKey(selection)
  }

  return JSON.stringify([
    selection.ownerId,
    'server',
    selection.projectId,
  ])
}

// ============================================================
// 6. Server active project storage
// ============================================================

/**
 * Separate from the legacy local project session.
 *
 * Stored in sessionStorage, not localStorage,
 * so active workspace navigation remains tab-scoped.
 */
export function activeServerProjectKey(
  ownerId: string,
): string {
  return (
    `quantdesk.research.active-server.v1:${ownerId}`
  )
}

export function restoreServerResearchReference(
  tabStorage: StorageService,
  ownerId: string,
): ServerResearchProjectReference | null {
  try {
    const projectId = tabStorage.getItem(
      activeServerProjectKey(ownerId),
    )

    if (!isServerProjectId(projectId)) {
      return null
    }

    return createServerResearchReference(
      ownerId,
      projectId,
    )
  } catch {
    return null
  }
}

// ============================================================
// 7. Existing local project restoration
// ============================================================

export function restoreLocalResearchTarget(
  storage: StorageService,
  tabStorage: StorageService,
  ownerId: string,
): LocalResearchProjectTarget | null {
  const project = restoreActiveProject(
    storage,
    tabStorage,
    ownerId,
  )

  if (!project) {
    return null
  }

  return createLocalResearchTarget(
    ownerId,
    project,
  )
}

// ============================================================
// 8. Unified session restoration
// ============================================================

export function restoreResearchSelection(
  storage: StorageService,
  tabStorage: StorageService,
  ownerId: string,
): ResearchStudioSelection | null {
  const server = restoreServerResearchReference(
    tabStorage,
    ownerId,
  )

  if (server) {
    return server
  }

  return restoreLocalResearchTarget(
    storage,
    tabStorage,
    ownerId,
  )
}

// ============================================================
// 9. Unified session persistence
// ============================================================

/**
 * Exactly one storage-specific active project
 * should be remembered for an account.
 *
 * This stores navigation metadata only.
 * It never stores or modifies source code.
 */
export function rememberResearchSelection(
  tabStorage: StorageService,
  ownerId: string,
  selection: ResearchStudioSelection | null,
): boolean {
  if (
    selection
    && !resolveResearchSelection(
      ownerId,
      selection,
    )
  ) {
    return false
  }

  const serverKey =
    activeServerProjectKey(ownerId)

  if (selection?.storage === 'server') {
    // Never restore a server UUID through
    // the legacy local project catalog.
    rememberActiveProject(
      tabStorage,
      ownerId,
      null,
    )

    tabStorage.setItem(
      serverKey,
      selection.projectId,
    )

    return true
  }

  // Local project selection, or return to dashboard.
  tabStorage.removeItem(serverKey)

  rememberActiveProject(
    tabStorage,
    ownerId,
    selection?.project.id ?? null,
  )

  return true
}

// ============================================================
// 10. Compatibility with existing target consumers
// ============================================================

export function rememberResearchTarget(
  tabStorage: StorageService,
  ownerId: string,
  target: ResearchProjectTarget | null,
): boolean {
  if (
    target
    && target.ownerId !== ownerId
  ) {
    return false
  }

  if (target?.storage === 'server') {
    if (!isServerProjectId(target.project.id)) {
      return false
    }

    return rememberResearchSelection(
      tabStorage,
      ownerId,
      createServerResearchReference(
        ownerId,
        target.project.id,
      ),
    )
  }

  return rememberResearchSelection(
    tabStorage,
    ownerId,
    target,
  )
}
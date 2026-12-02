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

/**
 * Explicitly distinguishes browser-backed projects from
 * server-backed projects.
 *
 * Storage must never be inferred from project identifiers.
 */
export type ResearchProjectTarget =
  | LocalResearchProjectTarget
  | ServerResearchProjectTarget

type StorageService = Pick<
  Storage,
  'getItem' | 'setItem' | 'removeItem'
>

// ============================================================
// 2. Target construction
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

// ============================================================
// 3. Account isolation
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

// ============================================================
// 4. Storage-specific workbench identity
// ============================================================

/**
 * Local and server projects with identical IDs must
 * never share the same mounted workbench identity.
 */
export function researchTargetKey(
  target: ResearchProjectTarget,
): string {
  return JSON.stringify([
    target.ownerId,
    target.storage,
    target.project.id,
  ])
}

// ============================================================
// 5. Existing local project restoration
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
// 6. Active local project session persistence
// ============================================================

/**
 * Only local targets may be stored in the legacy
 * active-project session.
 */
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

  rememberActiveProject(
    tabStorage,
    ownerId,
    target?.storage === 'local'
      ? target.project.id
      : null,
  )

  return true
}
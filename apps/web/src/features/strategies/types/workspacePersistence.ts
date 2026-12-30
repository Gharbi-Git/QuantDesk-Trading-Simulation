import {
  createTemplate,
  LEGACY_PROJECT_ID,
  loadProjects,
  workspaceKey,
} from './projects'

import {
  initialWorkspace,
  isValidWorkspace,
} from './workspace'

import type { WorkspaceNode } from './workspace'

type WorkspaceStorage = Pick<
  Storage,
  'getItem' | 'setItem' | 'removeItem'
>

export type WorkspaceLoad = {
  nodes: WorkspaceNode[]
  raw: string | null
  stored: boolean
  error: string | null
}

export type WorkspaceSave =
  | { ok: true; raw: string }
  | { ok: false; error: string }

export function loadWorkspaceSnapshot(
  storage: WorkspaceStorage,
  ownerId: string,
  projectId: string,
): WorkspaceLoad {
  try {
    const project = loadProjects(storage, ownerId).find(
      (item) => item.id === projectId,
    )

    if (!project) {
      throw new Error('Project no longer exists.')
    }

    const raw = storage.getItem(
      workspaceKey(ownerId, projectId),
    )

    if (raw === null) {
      if (projectId !== LEGACY_PROJECT_ID) {
        throw new Error('Saved workspace is missing.')
      }

      return {
        nodes: createTemplate('momentum'),
        raw,
        stored: false,
        error: null,
      }
    }

    const parsed = JSON.parse(raw)

    if (
      parsed?.version !== 1 ||
      !isValidWorkspace(parsed.nodes)
    ) {
      throw new Error('Invalid workspace.')
    }

    return {
      nodes: parsed.nodes,
      raw,
      stored: true,
      error: null,
    }
  } catch {
    return {
      nodes: [],
      raw: null,
      stored: false,
      error:
        'Could not restore the saved workspace. Saving is disabled until you reopen it.',
    }
  }
}

export function inMemoryWorkspace(): WorkspaceLoad {
  return {
    nodes: initialWorkspace,
    raw: null,
    stored: false,
    error: null,
  }
}

export function saveWorkspaceSnapshot(
  storage: WorkspaceStorage,
  ownerId: string,
  projectId: string,
  baseline: Pick<WorkspaceLoad, 'raw' | 'error'>,
  nodes: WorkspaceNode[],
): WorkspaceSave {
  if (baseline.error) {
    return { ok: false, error: baseline.error }
  }

  try {
    const exists = loadProjects(storage, ownerId).some(
      (item) => item.id === projectId,
    )

    if (!exists) {
      return {
        ok: false,
        error: 'Project no longer exists. Changes were not saved.',
      }
    }

    const key = workspaceKey(ownerId, projectId)
    const current = storage.getItem(key)

    if (current !== baseline.raw) {
      return {
        ok: false,
        error:
          'Workspace changed or was deleted elsewhere. Changes were not saved.',
      }
    }

    if (current === null && projectId !== LEGACY_PROJECT_ID) {
      return {
        ok: false,
        error: 'Saved workspace is missing. Changes were not saved.',
      }
    }

    if (!isValidWorkspace(nodes)) {
      return {
        ok: false,
        error: 'Invalid workspace. Changes were not saved.',
      }
    }

    const raw = JSON.stringify({
      version: 1,
      nodes,
      savedAt: new Date().toISOString(),
    })

    storage.setItem(key, raw)

    return { ok: true, raw }
  } catch {
    return {
      ok: false,
      error:
        'Unable to save. Browser storage or project catalog is unavailable.',
    }
  }
}

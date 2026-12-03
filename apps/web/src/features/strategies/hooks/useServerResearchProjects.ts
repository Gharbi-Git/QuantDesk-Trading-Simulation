import {
  useEffect,
  useState,
  useSyncExternalStore,
} from 'react'

import {
  researchProjectCatalog,
} from '../api/researchProjectCatalog'

import type {
  ResearchProjectCatalog,
  ResearchProjectIdentity,
} from '../api/researchProjectCatalog'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  CreateResearchProjectRequest,
  ResearchProjectResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Catalog state
// ============================================================

export type ServerResearchProjectStatus =
  | 'idle'
  | 'loading'
  | 'ready'
  | 'mutating'
  | 'error'

export interface ServerResearchProjectError {
  code: string
  message: string
  status: number
}

export interface ServerResearchProjectState {
  projects: ResearchProjectResponse[]
  status: ServerResearchProjectStatus
  error: ServerResearchProjectError | null

  /**
   * True when the catalog must be refreshed before
   * another mutation can safely be submitted.
   */
  requiresRefresh: boolean
}

export type ServerResearchProjectCatalog = Pick<
  ResearchProjectCatalog,
  'listAll' | 'create' | 'rename' | 'remove'
>

// ============================================================
// 2. State helpers
// ============================================================

function initialState(): ServerResearchProjectState {
  return {
    projects: [],
    status: 'idle',
    error: null,
    requiresRefresh: true,
  }
}

function describeError(
  error: unknown,
): ServerResearchProjectError {
  if (error instanceof ResearchApiError) {
    return {
      code: error.code,
      message: error.message,
      status: error.status,
    }
  }

  return {
    code: 'UNEXPECTED_ERROR',
    message:
      error instanceof Error
        ? error.message
        : 'The research operation could not be completed.',
    status: 0,
  }
}

function sortProjects(
  projects: ResearchProjectResponse[],
): ResearchProjectResponse[] {
  return [...projects].sort(
    (left, right) => {
      const dateDifference =
        Date.parse(right.updatedAtUtc)
        - Date.parse(left.updatedAtUtc)

      if (dateDifference !== 0) {
        return dateDifference
      }

      const nameDifference =
        left.name.localeCompare(right.name)

      return nameDifference !== 0
        ? nameDifference
        : left.id.localeCompare(right.id)
    },
  )
}

function sameId(
  left: string,
  right: string,
): boolean {
  return left.toLowerCase() === right.toLowerCase()
}

function upsertProject(
  projects: ResearchProjectResponse[],
  project: ResearchProjectResponse,
): ResearchProjectResponse[] {
  return sortProjects([
    ...projects.filter(
      (existing) =>
        !sameId(existing.id, project.id),
    ),
    project,
  ])
}

/**
 * These errors represent an explicitly rejected request.
 *
 * Other failures may indicate stale data or an uncertain
 * mutation outcome. Require a refresh in those situations.
 */
function requiresRefreshAfterFailure(
  error: ServerResearchProjectError,
): boolean {
  return !(
    error.status === 409
      && error.code === 'PROJECT_NAME_CONFLICT'
  ) && !(
    error.status === 400
      && error.code === 'INVALID_INPUT'
  )
}

// ============================================================
// 3. Observable project catalog controller
// ============================================================

/**
 * The controller is independent of React rendering.
 *
 * This allows asynchronous state transitions, concurrency
 * and cancellation to be tested without a browser DOM.
 */
export function createServerResearchProjects(
  catalog: ServerResearchProjectCatalog =
    researchProjectCatalog,
) {
  let state = initialState()

  let activeLoad: AbortController | null = null

  const listeners = new Set<() => void>()

  function publish(
    next: ServerResearchProjectState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  function getSnapshot(): ServerResearchProjectState {
    return state
  }

  function subscribe(
    listener: () => void,
  ): () => void {
    listeners.add(listener)

    return () => {
      listeners.delete(listener)
    }
  }

  function isBusy(): boolean {
    return (
      state.status === 'loading'
      || state.status === 'mutating'
    )
  }

  function canMutate(): boolean {
    return (
      state.status === 'ready'
      && !state.requiresRefresh
    )
  }

  // ----------------------------------------------------------
  // Refresh the authoritative catalog.
  // ----------------------------------------------------------

  async function refresh(): Promise<boolean> {
    if (isBusy()) {
      return false
    }

    const controller = new AbortController()

    activeLoad = controller

    publish({
      ...state,
      status: 'loading',
      error: null,
      requiresRefresh: true,
    })

    try {
      const projects =
        await catalog.listAll(controller.signal)

      // Ignore results belonging to a cancelled or
      // superseded load.
      if (
        activeLoad !== controller
        || controller.signal.aborted
      ) {
        return false
      }

      activeLoad = null

      publish({
        projects: sortProjects(projects),
        status: 'ready',
        error: null,
        requiresRefresh: false,
      })

      return true
    } catch (error) {
      if (
        activeLoad !== controller
        || controller.signal.aborted
      ) {
        return false
      }

      activeLoad = null

      publish({
        ...state,
        status: 'error',
        error: describeError(error),
        requiresRefresh: true,
      })

      return false
    }
  }

  // ----------------------------------------------------------
  // Cancel an in-flight catalog read.
  // ----------------------------------------------------------

  function cancelRefresh(): void {
    if (!activeLoad) {
      return
    }

    const controller = activeLoad

    activeLoad = null

    controller.abort()

    publish({
      ...state,
      status: 'idle',
      error: null,
      requiresRefresh: true,
    })
  }

  // ----------------------------------------------------------
  // Serialize mutations and preserve authoritative results.
  // ----------------------------------------------------------

  async function mutate(
    operation: () => Promise<
      ResearchProjectResponse[]
    >,
  ): Promise<boolean> {
    if (!canMutate()) {
      return false
    }

    publish({
      ...state,
      status: 'mutating',
      error: null,
    })

    try {
      const projects = await operation()

      publish({
        projects,
        status: 'ready',
        error: null,
        requiresRefresh: false,
      })

      return true
    } catch (error) {
      const failure = describeError(error)

      const requiresRefresh =
        requiresRefreshAfterFailure(failure)

      publish({
        ...state,
        status: requiresRefresh
          ? 'error'
          : 'ready',

        error: failure,
        requiresRefresh,
      })

      return false
    }
  }

  // ----------------------------------------------------------
  // Create a server-backed project.
  // ----------------------------------------------------------

  function create(
    request: CreateResearchProjectRequest,
  ): Promise<boolean> {
    return mutate(async () => {
      const project =
        await catalog.create(request)

      return upsertProject(
        state.projects,
        project,
      )
    })
  }

  // ----------------------------------------------------------
  // Rename with the version observed by the user.
  // ----------------------------------------------------------

  function rename(
    identity: ResearchProjectIdentity,
    name: string,
  ): Promise<boolean> {
    return mutate(async () => {
      const project = await catalog.rename(
        identity,
        name,
      )

      return upsertProject(
        state.projects,
        project,
      )
    })
  }

  // ----------------------------------------------------------
  // Remove after successful backend deletion.
  // ----------------------------------------------------------

  function remove(
    identity: ResearchProjectIdentity,
  ): Promise<boolean> {
    return mutate(async () => {
      await catalog.remove(identity)

      return state.projects.filter(
        (project) =>
          !sameId(
            project.id,
            identity.id,
          ),
      )
    })
  }

  function clearError(): void {
    // Do not dismiss errors that require reconciliation.
    if (
      state.requiresRefresh
      || isBusy()
    ) {
      return
    }

    publish({
      ...state,
      error: null,
    })
  }

  return {
    subscribe,
    getSnapshot,
    refresh,
    cancelRefresh,
    create,
    rename,
    remove,
    clearError,
  }
}

// ============================================================
// 4. React integration
// ============================================================

export function useServerResearchProjects(
  catalog: ServerResearchProjectCatalog =
    researchProjectCatalog,
) {
  const [controller] = useState(
    () => createServerResearchProjects(catalog),
  )

  const state = useSyncExternalStore(
    controller.subscribe,
    controller.getSnapshot,
    controller.getSnapshot,
  )

  useEffect(() => {
    void controller.refresh()

    return () => {
      controller.cancelRefresh()
    }
  }, [controller])

  const busy =
    state.status === 'loading'
    || state.status === 'mutating'

  const canMutate =
    state.status === 'ready'
    && !state.requiresRefresh

  return {
    ...state,
    busy,
    canMutate,

    refresh: controller.refresh,
    create: controller.create,
    rename: controller.rename,
    remove: controller.remove,
    clearError: controller.clearError,
  }
}
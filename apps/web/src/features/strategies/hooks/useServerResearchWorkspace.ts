import {
  useEffect,
  useMemo,
  useSyncExternalStore,
} from 'react'

import {
  areWorkspaceNodesEqual,
  researchWorkspaceAdapter,
} from '../api/researchWorkspaceAdapter'

import type {
  ResearchWorkspaceAdapter,
  ServerWorkspaceSnapshot,
} from '../api/researchWorkspaceAdapter'

import {
  ResearchApiError,
} from '../api/researchApi'

import {
  isValidWorkspace,
} from '../types/workspace'

import type {
  WorkspaceNode,
} from '../types/workspace'
import type {
  ReconciliationPlan,
} from '../types/workspaceReconciliation'

import type {
  WorkspaceMergeChoice,
} from '../types/workspaceMerge'

// ============================================================
// 1. Public workspace state
// ============================================================

export type ServerWorkspaceStatus =
  | 'idle'
  | 'loading'
  | 'ready'
  | 'saving'
  | 'conflict'
  | 'error'

export interface ServerWorkspaceError {
  code: string
  message: string
  status: number
}

export interface ServerWorkspaceState {
  readonly projectId: string

  readonly status: ServerWorkspaceStatus

  readonly baseline: ServerWorkspaceSnapshot | null

  readonly nodes: WorkspaceNode[]

  readonly dirty: boolean

  readonly error: ServerWorkspaceError | null

  /**
   * True when another save cannot safely proceed
   * without reconciling with the backend.
   */
  readonly requiresReload: boolean
}

export type ServerWorkspacePersistence = Pick<
  ResearchWorkspaceAdapter,
  'load' | 'save'
>

export interface ServerWorkspaceLoadOptions {
  /**
   * Must only be provided following explicit user
   * confirmation that unsaved changes can be discarded.
   */
  discardChanges?: boolean
}

type WorkspaceUpdater = (
  previous: WorkspaceNode[],
) => WorkspaceNode[]

// ============================================================
// 2. State and snapshot helpers
// ============================================================

function cloneNodes(
  nodes: readonly WorkspaceNode[],
): WorkspaceNode[] {
  return nodes.map((node) => ({ ...node }))
}

function cloneSnapshot(
  snapshot: ServerWorkspaceSnapshot,
): ServerWorkspaceSnapshot {
  return {
    project: {
      ...snapshot.project,
    },

    revision: snapshot.revision
      ? { ...snapshot.revision }
      : null,

    nodes: cloneNodes(snapshot.nodes),
  }
}

function initialState(
  projectId: string,
): ServerWorkspaceState {
  return {
    projectId,
    status: 'idle',
    baseline: null,
    nodes: [],
    dirty: false,
    error: null,
    requiresReload: true,
  }
}

function describeError(
  error: unknown,
): ServerWorkspaceError {
  if (error instanceof ResearchApiError) {
    return {
      code: error.code,
      message: error.message,
      status: error.status,
    }
  }

  return {
    code: 'UNEXPECTED_WORKSPACE_ERROR',

    message:
      error instanceof Error
        ? error.message
        : 'The workspace operation could not be completed.',

    status: 0,
  }
}

function calculateDirty(
  baseline: ServerWorkspaceSnapshot | null,
  nodes: WorkspaceNode[],
): boolean {
  return baseline !== null
    && !areWorkspaceNodesEqual(
      baseline.nodes,
      nodes,
    )
}

// ============================================================
// 3. Save failure classification
// ============================================================

/**
 * Only explicitly rejected requests are considered safe
 * for another user-initiated save without reconciliation.
 *
 * Unknown failures are treated conservatively because
 * a server mutation may already have been committed.
 */
function isRecoverableSaveRejection(
  error: ServerWorkspaceError,
): boolean {
  if (error.status === 0) {
    return (
      error.code === 'INVALID_WORKSPACE_REQUEST'
      || error.code === 'INVALID_REQUEST_BODY'
      || error.code === 'INVALID_CLIENT_ARGUMENT'
    )
  }

  if (error.status === 400) {
    return (
      error.code === 'INVALID_WORKSPACE'
      || error.code === 'INVALID_CSRF_TOKEN'
    )
  }

  if (error.status === 413) {
    return (
      error.code === 'WORKSPACE_ARCHIVE_LIMIT_EXCEEDED'
      || error.code === 'WORKSPACE_REQUEST_TOO_LARGE'
    )
  }

  if (error.status === 415) {
    return (
      error.code === 'UNSUPPORTED_CONTENT_TYPE'
    )
  }

  return false
}

export function canEditServerWorkspace(
  state: ServerWorkspaceState,
): boolean {
  return (
    state.baseline !== null
    && state.status !== 'loading'
  )
}

export function canSaveServerWorkspace(
  state: ServerWorkspaceState,
): boolean {
  return (
    state.status === 'ready'
    && state.baseline !== null
    && !state.requiresReload
    && (
      state.dirty
      || state.baseline.revision === null
    )
  )
}

// ============================================================
// 4. Observable asynchronous workspace controller
// ============================================================

/**
 * Owns the current working copy and the last confirmed
 * server revision for one research project.
 *
 * Published snapshots must be treated as immutable.
 * All workspace updates must pass through updateNodes
 * or replaceNodes.
 */
export function createServerResearchWorkspace(
  projectId: string,
  persistence: ServerWorkspacePersistence =
    researchWorkspaceAdapter,
) {
  let state = initialState(projectId)

  const listeners = new Set<() => void>()

  let activeLoad: {
    controller: AbortController
    previous: ServerWorkspaceState
  } | null = null

  // ----------------------------------------------------------
  // Observable state
  // ----------------------------------------------------------

  function getSnapshot(): ServerWorkspaceState {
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

  function publish(
    next: ServerWorkspaceState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  function isBusy(): boolean {
    return (
      state.status === 'loading'
      || state.status === 'saving'
    )
  }

  // ==========================================================
  // 5. Load the authoritative workspace
  // ==========================================================

  async function load(
    options: ServerWorkspaceLoadOptions = {},
  ): Promise<boolean> {
    if (isBusy()) {
      return false
    }

    // Never silently overwrite unsaved source.
    if (
      state.dirty
      && options.discardChanges !== true
    ) {
      return false
    }

    const operation = {
      controller: new AbortController(),
      previous: state,
    }

    activeLoad = operation

    publish({
      ...state,
      status: 'loading',
      error: null,
      requiresReload: true,
    })

    try {
      const response = await persistence.load(
        projectId,
        operation.controller.signal,
      )

      // Ignore stale and cancelled requests.
      if (
        activeLoad !== operation
        || operation.controller.signal.aborted
      ) {
        return false
      }

      const baseline = cloneSnapshot(response)

      // Saved and editable nodes are independent.
      const workingCopy = cloneNodes(
        baseline.nodes,
      )

      activeLoad = null

      publish({
        projectId,
        status: 'ready',
        baseline,
        nodes: workingCopy,
        dirty: false,
        error: null,
        requiresReload: false,
      })

      return true
    } catch (error) {
      if (
        activeLoad !== operation
        || operation.controller.signal.aborted
      ) {
        return false
      }

      activeLoad = null

      // Even an explicitly requested discard must
      // not destroy local changes when loading fails.
      publish({
        ...operation.previous,

        status: 'error',
        error: describeError(error),
        requiresReload: true,
      })

      return false
    }
  }

  // ==========================================================
  // 6. Cancel an outstanding load
  // ==========================================================

  function cancelLoad(): void {
    const operation = activeLoad

    if (!operation) {
      return
    }

    activeLoad = null

    operation.controller.abort()

    // Restore the exact state that preceded the load.
    publish(operation.previous)
  }

  // ==========================================================
  // 7. Working copy mutations
  // ==========================================================

  function replaceNodes(
    nextNodes: WorkspaceNode[],
  ): boolean {
    if (!canEditServerWorkspace(state)) {
      return false
    }

    if (!isValidWorkspace(nextNodes)) {
      throw new ResearchApiError(
        0,
        'INVALID_WORKING_COPY',
        'The working copy contains an invalid file hierarchy.',
      )
    }

    if (
      areWorkspaceNodesEqual(
        state.nodes,
        nextNodes,
      )
    ) {
      return false
    }

    const workingCopy = cloneNodes(nextNodes)

    publish({
      ...state,

      nodes: workingCopy,

      dirty: calculateDirty(
        state.baseline,
        workingCopy,
      ),

      // Clear correctable errors after editing,
      // but preserve unresolved conflicts.
      error:
        state.status === 'ready'
        && !state.requiresReload
          ? null
          : state.error,
    })

    return true
  }

  /**
   * Functional updates always use the latest working copy,
   * including changes made while a save is in progress.
   */
  function updateNodes(
    updater: WorkspaceUpdater,
  ): boolean {
    if (!canEditServerWorkspace(state)) {
      return false
    }

    const previous = cloneNodes(state.nodes)

    return replaceNodes(
      updater(previous),
    )
  }

  // ==========================================================
  // 8. Save the exact captured working copy
  // ==========================================================

  async function save(): Promise<boolean> {
    if (
      state.status !== 'ready'
      || state.baseline === null
      || state.requiresReload
    ) {
      return false
    }

    // A clean workspace with an existing revision
    // does not require another HTTP mutation.
    if (
      !state.dirty
      && state.baseline.revision !== null
    ) {
      return true
    }

    // Capture both snapshots before beginning
    // the asynchronous operation.
    const capturedBaseline =
      cloneSnapshot(state.baseline)

    const submittedNodes =
      cloneNodes(state.nodes)

    publish({
      ...state,
      status: 'saving',
      error: null,
    })

    try {
      const result = await persistence.save(
        capturedBaseline,
        submittedNodes,
      )

      const confirmedBaseline =
        cloneSnapshot({
          project: result.project,
          revision: result.revision,
          nodes: result.nodes,
        })

      // IMPORTANT:
      //
      // Do not replace the current working copy with
      // result.nodes. The user may have continued
      // editing while the HTTP save was in progress.
      //
      // Only the confirmed saved baseline advances.

      publish({
        ...state,

        status: 'ready',

        baseline: confirmedBaseline,

        dirty: calculateDirty(
          confirmedBaseline,
          state.nodes,
        ),

        error: null,
        requiresReload: false,
      })

      return true
    } catch (error) {
      const failure = describeError(error)

      const recoverable =
        isRecoverableSaveRejection(failure)

      publish({
        ...state,

        status:
          failure.status === 409
            ? 'conflict'
            : recoverable
              ? 'ready'
              : 'error',

        error: failure,

        requiresReload: !recoverable,
      })

      // The baseline and the current source remain
      // untouched. No automatic retries are attempted.
      return false
    }
  }
/**
 * Apply a prepared draft reconciliation without
 * performing a server mutation.
 *
 * The expected state must still be the exact
 * state captured before preparing the merge.
 */
function applyDraftReconciliation(
  expected: ServerWorkspaceState,
  plan: ReconciliationPlan,
  choices: ReadonlyMap<string, WorkspaceMergeChoice>,
): boolean {
  if (
    state !== expected
    || state.status !== 'ready'
    || state.baseline === null
    || state.dirty
    || state.requiresReload
  ) {
    return false
  }

  const snapshots = plan.getSnapshots()

  if (
    snapshots.source.kind !== 'draft'
    || snapshots.projectId.toLowerCase()
      !== projectId.toLowerCase()
  ) {
    return false
  }

  const result = plan.resolve(choices)

  if (result.status !== 'ready') {
    return false
  }

  const current = state.baseline

  const next = result.baseline

  if (
    next.project.id.toLowerCase()
      !== projectId.toLowerCase()
  ) {
    return false
  }

  const currentNumber =
    current.revision?.revisionNumber ?? 0

  const nextNumber =
    next.revision?.revisionNumber ?? 0

  const currentId =
    current.revision?.id.toLowerCase() ?? null

  const nextId =
    next.revision?.id.toLowerCase() ?? null

  // Never replace a newer observed revision with
  // an older reconciliation baseline.
  if (
    nextNumber < currentNumber
    || next.project.version < current.project.version
  ) {
    return false
  }

  if (
    (nextNumber === currentNumber)
    !== (nextId === currentId)
  ) {
    return false
  }

  // Immutable revisions must have identical source.
  if (
    nextId === currentId
    && !areWorkspaceNodesEqual(
      current.nodes,
      next.nodes,
    )
  ) {
    return false
  }

  if (
    !isValidWorkspace(next.nodes)
    || !isValidWorkspace(result.nodes)
  ) {
    return false
  }

  const baseline = cloneSnapshot(next)

  const workingCopy = cloneNodes(result.nodes)

  // Publish the baseline and working copy together.
  // There must never be an intermediate clean state.
  publish({
    ...state,

    status: 'ready',

    baseline,

    nodes: workingCopy,

    dirty: calculateDirty(
      baseline,
      workingCopy,
    ),

    error: null,

    requiresReload: false,
  })

  return true
}
  // ==========================================================
  // 9. Dismiss correctable errors
  // ==========================================================

  function clearError(): boolean {
    if (
      isBusy()
      || state.requiresReload
      || state.error === null
    ) {
      return false
    }

    publish({
      ...state,
      error: null,
    })

    return true
  }

return {
  getSnapshot,
  subscribe,
  load,
  cancelLoad,
  replaceNodes,
  updateNodes,
  save,
  clearError,
  applyDraftReconciliation,
}
}

// ============================================================
// 10. React integration
// ============================================================

/**
 * The consuming workbench must be mounted using its
 * storage-aware owner/project identity.
 *
 * The controller is also recreated if its project ID
 * or persistence implementation changes.
 */
export function useServerResearchWorkspace(
  projectId: string,
  persistence: ServerWorkspacePersistence =
    researchWorkspaceAdapter,
) {
  const controller = useMemo(
    () => createServerResearchWorkspace(
      projectId,
      persistence,
    ),
    [projectId, persistence],
  )

  const state = useSyncExternalStore(
    controller.subscribe,
    controller.getSnapshot,
    controller.getSnapshot,
  )

  useEffect(() => {
    void controller.load()

    return () => {
      // Reads can safely be cancelled.
      //
      // Do not abort a submitted mutation and assume
      // that the server has rolled it back.
      controller.cancelLoad()
    }
  }, [controller])

  const project =
    state.baseline?.project ?? null

  const revision =
    state.baseline?.revision ?? null

  const savedNodes =
    state.baseline?.nodes ?? []

  const canEdit =
    canEditServerWorkspace(state)

  const canSave =
    canSaveServerWorkspace(state)

  const busy =
    state.status === 'loading'
    || state.status === 'saving'

  return {
  ...state,

  getSnapshot: controller.getSnapshot,

  subscribe: controller.subscribe,

  project,
  revision,
  savedNodes,

    canEdit,
    canSave,
    busy,

    load: controller.load,
    replaceNodes: controller.replaceNodes,
    updateNodes: controller.updateNodes,
    save: controller.save,
    clearError: controller.clearError,
    applyDraftReconciliation:
  controller.applyDraftReconciliation,
  }
}

export type ServerResearchWorkspace =
  ReturnType<typeof useServerResearchWorkspace>
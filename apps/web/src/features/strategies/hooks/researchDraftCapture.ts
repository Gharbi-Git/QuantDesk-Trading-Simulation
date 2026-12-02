import {
  areWorkspaceNodesEqual,
} from '../api/researchWorkspaceAdapter'

import type {
  ServerWorkspaceSnapshot,
} from '../api/researchWorkspaceAdapter'

import type {
  ServerWorkspaceState,
} from './useServerResearchWorkspace'

import {
  researchDraftRepository,
} from '../types/researchDrafts'

import type {
  ResearchDraft,
  ResearchDraftContent,
  ResearchDraftIdentity,
  ResearchDraftRepository,
} from '../types/researchDrafts'

// ============================================================
// 1. Public contracts
// ============================================================

export type DraftCaptureStatus =
  | 'idle'
  | 'writing'
  | 'stored'
  | 'error'

export interface DraftCaptureState {
  status: DraftCaptureStatus
  generation: number | null
  error: string | null
}

export type DraftCaptureRepository = Pick<
  ResearchDraftRepository,
  'save' | 'remove'
>

export type DraftCompatibility =
  | 'already-saved'
  | 'compatible'
  | 'stale'

// ============================================================
// 2. Recovery compatibility
// ============================================================

/**
 * A compatible draft must have been created from the
 * current authoritative server revision.
 *
 * Source that already matches the server does not
 * require recovery, regardless of its original revision.
 */
export function classifyResearchDraft(
  draft: ResearchDraft,
  baseline: ServerWorkspaceSnapshot,
): DraftCompatibility {
  if (
    draft.projectId.toLowerCase()
    !== baseline.project.id.toLowerCase()
  ) {
    return 'stale'
  }

  if (
    areWorkspaceNodesEqual(
      draft.nodes,
      baseline.nodes,
    )
  ) {
    return 'already-saved'
  }

  const currentRevisionId =
    baseline.revision?.id.toLowerCase() ?? null

  const currentRevisionNumber =
    baseline.revision?.revisionNumber ?? 0

  if (
    draft.baseRevisionId?.toLowerCase()
      === currentRevisionId
    && draft.baseRevisionNumber
      === currentRevisionNumber
  ) {
    return 'compatible'
  }

  if (
    draft.baseRevisionId === null
    && currentRevisionId === null
    && draft.baseRevisionNumber === 0
  ) {
    return 'compatible'
  }

  return 'stale'
}

// ============================================================
// 3. Capture policy
// ============================================================

/**
 * Preserve source while a mutation is pending, even
 * if it happens to match the previous saved baseline.
 *
 * Also preserve source after uncertain server outcomes.
 */
export function createDraftContent(
  state: ServerWorkspaceState,
): ResearchDraftContent | null {
  if (!state.baseline) {
    return null
  }

  if (
    !state.dirty
    && state.status !== 'saving'
    && !state.requiresReload
  ) {
    return null
  }

  return {
    baseRevisionId:
      state.baseline.revision?.id ?? null,

    baseRevisionNumber:
      state.baseline.revision?.revisionNumber ?? 0,

    nodes: state.nodes.map(
      (node) => ({ ...node }),
    ),
  }
}

function sameContent(
  left: ResearchDraftContent | null,
  right: ResearchDraftContent | null,
): boolean {
  if (left === null || right === null) {
    return left === right
  }

  return (
    left.baseRevisionId === right.baseRevisionId
    && left.baseRevisionNumber
      === right.baseRevisionNumber
    && areWorkspaceNodesEqual(
      left.nodes,
      right.nodes,
    )
  )
}

// ============================================================
// 4. Serialized recovery capture controller
// ============================================================

export function createResearchDraftCapture(
  identity: ResearchDraftIdentity,
  repository: DraftCaptureRepository =
    researchDraftRepository,
) {
  let state: DraftCaptureState = {
    status: 'idle',
    generation: null,
    error: null,
  }

  let generation: number | null = null

  let desired: ResearchDraftContent | null =
    null

  let persisted: ResearchDraftContent | null =
    null

  let pending = false
  let failed = false

  let task: Promise<void> | null = null

  const listeners = new Set<() => void>()

  // ----------------------------------------------------------
  // Observable state
  // ----------------------------------------------------------

  function getSnapshot(): DraftCaptureState {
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
    status: DraftCaptureStatus,
    error: string | null = null,
  ): void {
    state = {
      status,
      generation,
      error,
    }

    for (const listener of listeners) {
      listener()
    }
  }

  // ==========================================================
  // 5. Process the latest requested snapshot
  // ==========================================================

  async function drain(): Promise<void> {
    while (pending && !failed) {
      pending = false

      const target = desired

      try {
        if (target === null) {
          // Only delete this controller's own draft.
          // Never delete another editing session's draft.
          if (generation !== null) {
            await repository.remove(
              identity,
              generation,
            )
          }

          generation = null
          persisted = null
        } else if (
          !sameContent(
            target,
            persisted,
          )
        ) {
          const saved =
            await repository.save(
              identity,
              target,
              generation,
            )

          generation = saved.generation

          persisted = target
        }
      } catch (error) {
        // Pause after failures. Retain the latest
        // desired snapshot for an explicit retry.
        failed = true
        pending = true

        publish(
          'error',

          error instanceof Error
            ? error.message
            : 'Browser recovery draft could not be stored.',
        )

        return
      }
    }

    publish(
      generation === null
        ? 'idle'
        : 'stored',
    )
  }

  function kick(): void {
    if (
      task !== null
      || !pending
      || failed
    ) {
      return
    }

    // Schedule the operation before notifying
    // subscribers so reentrant calls cannot start
    // another transaction.
    task = Promise.resolve()
      .then(drain)
      .finally(() => {
        task = null

        if (pending && !failed) {
          kick()
        }
      })

    publish('writing')
  }

  // ==========================================================
  // 6. Observe changes to the working copy
  // ==========================================================

  function observe(
    workspace: ServerWorkspaceState,
  ): void {
    if (
      workspace.projectId.toLowerCase()
      !== identity.projectId.toLowerCase()
    ) {
      return
    }

    if (
      workspace.baseline === null
      || workspace.status === 'loading'
    ) {
      // Loading must not remove an existing draft.
      return
    }

    if (
      workspace.baseline.project.id.toLowerCase()
      !== identity.projectId.toLowerCase()
    ) {
      return
    }

    const next =
      createDraftContent(workspace)

    if (
      sameContent(
        desired,
        next,
      )
    ) {
      return
    }

    desired = next

    pending = true

    kick()
  }

  // ==========================================================
  // 7. Explicit storage retry
  // ==========================================================

  function retry(): void {
    if (!failed) {
      return
    }

    failed = false
    pending = true

    kick()
  }

  // ==========================================================
  // 8. Await outstanding writes
  // ==========================================================

  /**
   * Used by tests and future navigation coordination.
   *
   * A resolved true means that the latest requested
   * recovery operation finished without a known error.
   */
  async function flush(): Promise<boolean> {
    while (task !== null) {
      await task
    }

    return !failed
  }

  return {
    identity,

    getSnapshot,
    subscribe,
    observe,
    retry,
    flush,
  }
}

export type ResearchDraftCapture =
  ReturnType<typeof createResearchDraftCapture>
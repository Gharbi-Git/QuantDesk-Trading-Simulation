import {
  useEffect,
  useRef,
  useState,
} from 'react'

import {
  workspaceReconciliation,
} from '../types/workspaceReconciliation'

import type {
  ReconciliationPlan,
  WorkspaceReconciliation,
} from '../types/workspaceReconciliation'

import {
  createResearchDraftIdentity,
  researchDraftRepository,
} from '../types/researchDrafts'

import type {
  ResearchDraftRepository,
} from '../types/researchDrafts'

import type {
  ServerWorkspaceState,
} from './useServerResearchWorkspace'

import type {
  WorkspaceMergeChoice,
} from '../types/workspaceMerge'

// ============================================================
// 1. Public contracts
// ============================================================

export interface PreparedLiveReconciliation {
  plan: ReconciliationPlan

  apply: (
    choices: ReadonlyMap<string, WorkspaceMergeChoice>,
  ) => boolean
}

export interface LiveReconciliationWorkspace {
  getSnapshot: () => ServerWorkspaceState

  applyLiveReconciliation: (
    expected: ServerWorkspaceState,
    plan: ReconciliationPlan,
    choices: ReadonlyMap<string, WorkspaceMergeChoice>,
  ) => boolean
}

export type LiveReconciliationReader = Pick<
  WorkspaceReconciliation,
  'prepareLiveConflict'
>

export type LiveReconciliationBackup = Pick<
  ResearchDraftRepository,
  'save'
>

export type LiveReconciliationState =
  | {
      phase: 'idle'
    }
  | {
      phase: 'preparing'
    }
  | {
      phase: 'review'
      session: PreparedLiveReconciliation
    }
  | {
      phase: 'error'
      message: string
    }

// ============================================================
// 2. Availability
// ============================================================

export function canResolveLiveWorkspaceConflict(
  state: ServerWorkspaceState,
): boolean {
  return (
    state.status === 'conflict'
    && state.requiresReload
    && state.baseline !== null
  )
}

// ============================================================
// 3. Prepare a live reconciliation session
// ============================================================

/**
 * Prepare a read-only merge plan and retain an independent
 * backup of the original conflicting working copy.
 *
 * Applying the plan is a separate synchronous operation.
 */
export async function prepareLiveWorkspaceSession(
  ownerId: string,

  workspace: LiveReconciliationWorkspace,

  signal?: AbortSignal,

  reconciliation: LiveReconciliationReader =
    workspaceReconciliation,

  repository: LiveReconciliationBackup =
    researchDraftRepository,
): Promise<PreparedLiveReconciliation> {
  signal?.throwIfAborted()

  const expected = workspace.getSnapshot()

  const baseline = expected.baseline

  if (
    !canResolveLiveWorkspaceConflict(expected)
    || baseline === null
  ) {
    throw new Error(
      'An unresolved server revision conflict is required.',
    )
  }

  const plan =
    await reconciliation.prepareLiveConflict(
      ownerId,
      expected,
      signal,
    )

  signal?.throwIfAborted()

  if (workspace.getSnapshot() !== expected) {
    throw new Error(
      'The working copy changed during conflict preparation. Try again.',
    )
  }

  const snapshots = plan.getSnapshots()

  // ----------------------------------------------------------
  // Validate the reconciliation identity
  // ----------------------------------------------------------

  if (
    snapshots.ownerId !== ownerId
    || snapshots.source.kind !== 'live-conflict'
    || snapshots.projectId.toLowerCase()
      !== expected.projectId.toLowerCase()
  ) {
    throw new Error(
      'The prepared reconciliation has an invalid identity.',
    )
  }

  const originalRevisionNumber =
    baseline.revision?.revisionNumber ?? 0

  const currentRevisionNumber =
    snapshots.server.revision?.revisionNumber ?? 0

  if (
    currentRevisionNumber <= originalRevisionNumber
  ) {
    throw new Error(
      'The server did not return a newer workspace revision. Retry conflict preparation.',
    )
  }

  // ----------------------------------------------------------
  // Preserve an independent pre-reconciliation backup
  // ----------------------------------------------------------

  const backupIdentity =
    createResearchDraftIdentity(
      ownerId,
      expected.projectId,
    )

  try {
    await repository.save(
      backupIdentity,

      {
        baseRevisionId:
          baseline.revision?.id ?? null,

        baseRevisionNumber:
          originalRevisionNumber,

        nodes: expected.nodes.map(
          (node) => ({ ...node }),
        ),
      },

      null,
    )
  } catch (exception) {
    signal?.throwIfAborted()

    const message =
      exception instanceof Error
        ? exception.message
        : 'Unknown browser storage error.'

    throw new Error(
      'The original conflicting source could not be backed up. '
      + 'Your working copy has not been changed. '
      + message,
    )
  }

  signal?.throwIfAborted()

  if (workspace.getSnapshot() !== expected) {
    throw new Error(
      'The working copy changed while its recovery backup was being stored.',
    )
  }

  // ----------------------------------------------------------
  // Guarded application
  // ----------------------------------------------------------

  let applied = false

  return {
    plan,

    apply(
      choices: ReadonlyMap<
        string,
        WorkspaceMergeChoice
      >,
    ): boolean {
      if (
        applied
        || signal?.aborted
        || workspace.getSnapshot() !== expected
      ) {
        return false
      }

      const success =
        workspace.applyLiveReconciliation(
          expected,
          plan,
          choices,
        )

      if (success) {
        applied = true
      }

      return success
    },
  }
}

// ============================================================
// 4. React lifecycle integration
// ============================================================

export function useLiveWorkspaceReconciliation(
  ownerId: string,

  workspace: LiveReconciliationWorkspace,
) {
  const [state, setState] =
    useState<LiveReconciliationState>({
      phase: 'idle',
    })

  const activeRequest =
    useRef<AbortController | null>(null)

  const {
    getSnapshot,
    applyLiveReconciliation,
  } = workspace

  const available =
    canResolveLiveWorkspaceConflict(
      getSnapshot(),
    )

  // ----------------------------------------------------------
  // Request cleanup
  // ----------------------------------------------------------

  useEffect(() => {
    return () => {
      activeRequest.current?.abort()

      activeRequest.current = null
    }
  }, [])

  // ----------------------------------------------------------
  // Modal availability
  // ----------------------------------------------------------

  function isOpen(): boolean {
    return activeRequest.current !== null
  }

  // ----------------------------------------------------------
  // Cancel reconciliation
  // ----------------------------------------------------------

  function cancel(): void {
    activeRequest.current?.abort()

    activeRequest.current = null

    setState({
      phase: 'idle',
    })
  }

  // ----------------------------------------------------------
  // Begin conflict preparation
  // ----------------------------------------------------------

  async function begin(): Promise<void> {
    if (
      activeRequest.current !== null
      || !canResolveLiveWorkspaceConflict(
        getSnapshot(),
      )
    ) {
      return
    }

    const controller =
      new AbortController()

    activeRequest.current = controller

    setState({
      phase: 'preparing',
    })

    try {
      const prepared =
        await prepareLiveWorkspaceSession(
          ownerId,

          {
            getSnapshot,
            applyLiveReconciliation,
          },

          controller.signal,
        )

      if (
        controller.signal.aborted
        || activeRequest.current !== controller
      ) {
        return
      }

      const session: PreparedLiveReconciliation = {
        plan: prepared.plan,

        apply(
          choices: ReadonlyMap<
            string,
            WorkspaceMergeChoice
          >,
        ): boolean {
          if (
            controller.signal.aborted
            || activeRequest.current !== controller
          ) {
            return false
          }

          const applied =
            prepared.apply(choices)

          if (applied) {
            // The existing draft capture subscription
            // observes the atomic workspace transition.

            cancel()
          }

          return applied
        },
      }

      setState({
        phase: 'review',

        session,
      })
    } catch (exception) {
      if (
        controller.signal.aborted
        || activeRequest.current !== controller
      ) {
        return
      }

      setState({
        phase: 'error',

        message:
          exception instanceof Error
            ? exception.message
            : 'Live conflict reconciliation failed.',
      })
    }
  }

  // ----------------------------------------------------------
  // Retry failed reconciliation
  // ----------------------------------------------------------

  function retry(): void {
    cancel()

    void begin()
  }

  // ----------------------------------------------------------
  // Public hook interface
  // ----------------------------------------------------------

  return {
    state,

    available,

    isOpen,

    begin,
    cancel,
    retry,
  }
}

export type LiveWorkspaceReconciliation =
  ReturnType<typeof useLiveWorkspaceReconciliation>
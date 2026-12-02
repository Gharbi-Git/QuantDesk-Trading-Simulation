import {
  useEffect,
  useMemo,
  useState,
  useSyncExternalStore,
} from 'react'

import {
  classifyResearchDraft,
  createResearchDraftCapture,
} from './researchDraftCapture'

import type {
  DraftCompatibility,
} from './researchDraftCapture'

import type {
  ServerResearchWorkspace,
} from './useServerResearchWorkspace'

import {
  createResearchDraftIdentity,
  researchDraftRepository,
} from '../types/researchDrafts'

import type {
  ResearchDraft,
  ResearchDraftRepository,
} from '../types/researchDrafts'

// ============================================================
// 1. Recovery contracts
// ============================================================

export type DraftRecoveryPhase =
  | 'checking'
  | 'choice'
  | 'ready'

export interface DraftRecoveryCandidate {
  draft: ResearchDraft
  compatibility: DraftCompatibility
}

type RecoveryWorkspace = Pick<
  ServerResearchWorkspace,
  | 'baseline'
  | 'getSnapshot'
  | 'subscribe'
  | 'replaceNodes'
>

// ============================================================
// 2. React recovery coordination
// ============================================================

export function useResearchDraftRecovery(
  ownerId: string,
  projectId: string,
  workspace: RecoveryWorkspace,
  repository: ResearchDraftRepository =
    researchDraftRepository,
) {
  const capture = useMemo(
    () =>
      createResearchDraftCapture(
        createResearchDraftIdentity(
          ownerId,
          projectId,
        ),
        repository,
      ),
    [ownerId, projectId, repository],
  )

  const captureState = useSyncExternalStore(
    capture.subscribe,
    capture.getSnapshot,
    capture.getSnapshot,
  )

  const [phase, setPhase] =
    useState<DraftRecoveryPhase>('checking')

  const [candidates, setCandidates] =
    useState<DraftRecoveryCandidate[]>([])

  const [error, setError] =
    useState<string | null>(null)

  const [busy, setBusy] =
    useState(false)

  const [attempt, setAttempt] =
    useState(0)

  const {
    getSnapshot,
    subscribe,
    replaceNodes,
  } = workspace

  const hasBaseline =
    workspace.baseline !== null

  // ==========================================================
  // 3. Discover recovery candidates
  // ==========================================================

  useEffect(() => {
    if (!hasBaseline) {
      return
    }

    let cancelled = false

    async function discover(): Promise<void> {
      try {
        const drafts =
          await repository.list({
            ownerId,
            projectId,
          })

        if (cancelled) {
          return
        }

        const baseline =
          getSnapshot().baseline

        if (!baseline) {
          return
        }

        const available =
          drafts
            .filter(
              (draft) =>
                draft.ownerId === ownerId
                && draft.projectId.toLowerCase()
                  === projectId.toLowerCase(),
            )
            .map((draft) => ({
              draft,

              compatibility:
                classifyResearchDraft(
                  draft,
                  baseline,
                ),
            }))
            .filter(
              (candidate) =>
                candidate.compatibility
                !== 'already-saved',
            )

        setCandidates(available)

        setError(null)

        setPhase(
          available.length > 0
            ? 'choice'
            : 'ready',
        )
      } catch (exception) {
        if (cancelled) {
          return
        }

        setError(
          exception instanceof Error
            ? exception.message
            : 'Recovery drafts could not be inspected.',
        )

        // A recovery database failure must not make
        // normal server workspaces inaccessible.
        setPhase('choice')
      }
    }

    void discover()

    return () => {
      cancelled = true
    }
  }, [
    hasBaseline,
    ownerId,
    projectId,
    repository,
    getSnapshot,
    attempt,
  ])

  // ==========================================================
  // 4. Begin automatic capture after recovery is resolved
  // ==========================================================

  useEffect(() => {
    if (phase !== 'ready') {
      return
    }

    function observe(): void {
      capture.observe(
        getSnapshot(),
      )
    }

    const unsubscribe =
      subscribe(observe)

    observe()

    return () => {
      unsubscribe()

      // Do not cancel an outstanding IndexedDB write.
      // It may still finish after application navigation.
    }
  }, [
    phase,
    capture,
    subscribe,
    getSnapshot,
  ])

  // ==========================================================
  // 5. Recover a compatible draft
  // ==========================================================

  function recover(
    draftId: string,
  ): boolean {
    if (
      phase !== 'choice'
      || busy
    ) {
      return false
    }

    const candidate =
      candidates.find(
        (item) =>
          item.draft.draftId === draftId,
      )

    const current = getSnapshot()

    if (
      !candidate
      || !current.baseline
      || current.status !== 'ready'
      || current.requiresReload
      || current.dirty
    ) {
      return false
    }

    // Recheck compatibility against the latest
    // authoritative baseline before modifying source.
    if (
      classifyResearchDraft(
        candidate.draft,
        current.baseline,
      ) !== 'compatible'
    ) {
      setError(
        'This draft no longer matches the current server revision.',
      )

      return false
    }

    try {
      const restored = replaceNodes(
        candidate.draft.nodes,
      )

      if (!restored) {
        return false
      }

      // Fork the recovered source into this session's
      // own draft ID. Never take ownership of an
      // existing draft from another browser tab.
      capture.observe(
        getSnapshot(),
      )

      setError(null)
      setPhase('ready')

      return true
    } catch (exception) {
      setError(
        exception instanceof Error
          ? exception.message
          : 'The recovery draft could not be restored.',
      )

      return false
    }
  }

  // ==========================================================
  // 6. Continue using the server version
  // ==========================================================

  function continueWithSavedVersion(): void {
    if (
      phase !== 'choice'
      || busy
    ) {
      return
    }

    // Do not implicitly delete existing drafts.
    setError(null)

    setPhase('ready')
  }

  // ==========================================================
  // 7. Explicitly delete a recovery draft
  // ==========================================================

  async function discard(
    draftId: string,
  ): Promise<boolean> {
    if (
      phase !== 'choice'
      || busy
    ) {
      return false
    }

    const candidate =
      candidates.find(
        (item) =>
          item.draft.draftId === draftId,
      )

    if (!candidate) {
      return false
    }

    setBusy(true)
    setError(null)

    try {
      await repository.remove(
        {
          ownerId,
          projectId,
          draftId,
        },

        candidate.draft.generation,
      )

      setCandidates(
        (previous) =>
          previous.filter(
            (item) =>
              item.draft.draftId !== draftId,
          ),
      )

      return true
    } catch (exception) {
      setError(
        exception instanceof Error
          ? exception.message
          : 'The recovery draft could not be deleted.',
      )

      return false
    } finally {
      setBusy(false)
    }
  }

  // ==========================================================
  // 8. Retry recovery discovery
  // ==========================================================

  function retryDiscovery(): void {
    if (
      phase !== 'choice'
      || busy
    ) {
      return
    }

    setError(null)
    setPhase('checking')
    setAttempt((previous) => previous + 1)
  }

  return {
    phase,
    candidates,
    error,
    busy,

    captureState,

    recover,
    discard,
    continueWithSavedVersion,
    retryDiscovery,

    retryCapture: capture.retry,
    flushCapture: capture.flush,
  }
}

export type ResearchDraftRecovery =
  ReturnType<typeof useResearchDraftRecovery>
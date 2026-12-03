import {
  useEffect,
  useMemo,
  useSyncExternalStore,
} from 'react'

import {
  researchRevisionCatalog,
} from '../api/researchRevisionCatalog'

import type {
  ResearchRevisionCatalog,
  ResearchRevisionPage,
} from '../api/researchRevisionCatalog'

import {
  researchWorkspaceHistory,
} from '../api/researchWorkspaceHistory'

import type {
  ResearchWorkspaceRevisionResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Public contracts
// ============================================================

type Revision = ResearchWorkspaceRevisionResponse

export type RevisionHistoryReader = Pick<
  typeof researchWorkspaceHistory,
  'loadRevision'
>

export type RevisionHistoryCatalog = Pick<
  ResearchRevisionCatalog,
  'listPage' | 'listNext'
>

export type HistoricalSnapshot = Awaited<
  ReturnType<RevisionHistoryReader['loadRevision']>
>

export interface RevisionHistoryState {
  readonly page: ResearchRevisionPage | null

  readonly revisions: Revision[]

  readonly loading: boolean

  readonly error: string | null

  readonly headChanged: boolean

  readonly selectedRevision: Revision | null

  readonly detail: HistoricalSnapshot | null

  readonly detailLoading: boolean

  readonly detailError: string | null
}

// ============================================================
// 2. State helpers
// ============================================================

function initialState(): RevisionHistoryState {
  return {
    page: null,

    revisions: [],

    loading: false,

    error: null,

    headChanged: false,

    selectedRevision: null,

    detail: null,

    detailLoading: false,

    detailError: null,
  }
}

function describeError(
  error: unknown,
): string {
  return error instanceof Error
    ? error.message
    : 'The revision history operation failed.'
}

function normalizeId(
  id: string | null,
): string | null {
  return id?.toLowerCase() ?? null
}

function sameHead(
  first: ResearchRevisionPage,
  second: ResearchRevisionPage,
): boolean {
  return (
    normalizeId(first.projectId)
      === normalizeId(second.projectId)
    && normalizeId(first.currentRevisionId)
      === normalizeId(second.currentRevisionId)
    && first.currentRevisionNumber
      === second.currentRevisionNumber
  )
}

function sameRevision(
  first: Revision,
  second: Revision,
): boolean {
  return (
    normalizeId(first.id)
      === normalizeId(second.id)
    && normalizeId(first.projectId)
      === normalizeId(second.projectId)
    && first.revisionNumber
      === second.revisionNumber
    && first.formatVersion
      === second.formatVersion
    && first.archiveDigest
      === second.archiveDigest
    && first.compressedSizeBytes
      === second.compressedSizeBytes
    && first.uncompressedSizeBytes
      === second.uncompressedSizeBytes
    && first.entryCount
      === second.entryCount
    && Date.parse(first.createdAtUtc)
      === Date.parse(second.createdAtUtc)
  )
}

// ============================================================
// 3. Observable history controller
// ============================================================

export function createResearchRevisionHistory(
  projectId: string,

  catalog: RevisionHistoryCatalog =
    researchRevisionCatalog,

  reader: RevisionHistoryReader =
    researchWorkspaceHistory,

  pageSize = 50,
) {
  let state = initialState()

  const listeners =
    new Set<() => void>()

  let historyRequest:
    AbortController | null = null

  let detailRequest:
    AbortController | null = null

  function getSnapshot(): RevisionHistoryState {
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
    next: RevisionHistoryState,
  ): void {
    state = next

    for (const listener of listeners) {
      listener()
    }
  }

  // ==========================================================
  // 4. Request cancellation
  // ==========================================================

  function cancel(): void {
    historyRequest?.abort()
    detailRequest?.abort()

    historyRequest = null
    detailRequest = null

    if (
      state.loading
      || state.detailLoading
    ) {
      publish({
        ...state,

        loading: false,

        detailLoading: false,
      })
    }
  }

  // ==========================================================
  // 5. Refresh the authoritative revision history
  // ==========================================================

  async function refresh(): Promise<boolean> {
    cancel()

    const request =
      new AbortController()

    historyRequest = request

    publish({
      ...initialState(),

      loading: true,
    })

    try {
      const page =
        await catalog.listPage(
          projectId,
          {
            limit: pageSize,
          },
          request.signal,
        )

      if (
        request.signal.aborted
        || historyRequest !== request
      ) {
        return false
      }

      if (
        normalizeId(page.projectId)
        !== normalizeId(projectId)
      ) {
        throw new Error(
          'The revision history belongs to another project.',
        )
      }

      historyRequest = null

      publish({
        ...state,

        page,

        revisions: page.items.map(
          (revision) => ({
            ...revision,
          }),
        ),

        loading: false,

        error: null,
      })

      return true
    } catch (error) {
      if (
        request.signal.aborted
        || historyRequest !== request
      ) {
        return false
      }

      historyRequest = null

      publish({
        ...state,

        loading: false,

        error: describeError(error),
      })

      return false
    }
  }

  // ==========================================================
  // 6. Load older revisions
  // ==========================================================

  async function loadMore(): Promise<boolean> {
    const previousPage =
      state.page

    if (
      historyRequest !== null
      || state.loading
      || state.headChanged
      || previousPage === null
      || !previousPage.hasMore
    ) {
      return false
    }

    const request =
      new AbortController()

    historyRequest = request

    publish({
      ...state,

      loading: true,

      error: null,
    })

    try {
      const next =
        await catalog.listNext(
          previousPage,
          request.signal,
        )

      if (
        request.signal.aborted
        || historyRequest !== request
      ) {
        return false
      }

      if (next === null) {
        throw new Error(
          'The expected revision history page is unavailable.',
        )
      }

      if (
        normalizeId(next.projectId)
        !== normalizeId(projectId)
      ) {
        throw new Error(
          'The revision history belongs to another project.',
        )
      }

      // If another tab commits a revision while
      // history is being browsed, do not combine
      // pages describing different current revisions.

      if (!sameHead(previousPage, next)) {
        historyRequest = null

        publish({
          ...state,

          loading: false,

          headChanged: true,
        })

        return false
      }

      const identifiers = new Set(
        state.revisions.map(
          (revision) =>
            normalizeId(revision.id),
        ),
      )

      let previousNumber =
        state.revisions.at(-1)
          ?.revisionNumber
        ?? Number.POSITIVE_INFINITY

      for (const revision of next.items) {
        const identifier =
          normalizeId(revision.id)

        if (
          identifiers.has(identifier)
          || revision.revisionNumber
            >= previousNumber
        ) {
          throw new Error(
            'The revision history contains duplicate or unordered entries.',
          )
        }

        identifiers.add(identifier)

        previousNumber =
          revision.revisionNumber
      }

      historyRequest = null

      publish({
        ...state,

        page: next,

        revisions: [
          ...state.revisions,

          ...next.items.map(
            (revision) => ({
              ...revision,
            }),
          ),
        ],

        loading: false,

        error: null,
      })

      return true
    } catch (error) {
      if (
        request.signal.aborted
        || historyRequest !== request
      ) {
        return false
      }

      historyRequest = null

      publish({
        ...state,

        loading: false,

        error: describeError(error),
      })

      return false
    }
  }

  // ==========================================================
  // 7. Inspect historical workspace source
  // ==========================================================

  async function inspect(
    revisionId: string,
  ): Promise<boolean> {
    const revision =
      state.revisions.find(
        (item) =>
          normalizeId(item.id)
          === normalizeId(revisionId),
      )

    if (!revision) {
      return false
    }

    // Only one historical detail request may
    // control the selected source preview.

    detailRequest?.abort()

    const request =
      new AbortController()

    detailRequest = request

    publish({
      ...state,

      selectedRevision: revision,

      detail: null,

      detailLoading: true,

      detailError: null,
    })

    try {
      const detail =
        await reader.loadRevision(
          projectId,
          revision.id,
          request.signal,
        )

      if (
        request.signal.aborted
        || detailRequest !== request
      ) {
        return false
      }

      // The historical revision must match the
      // immutable metadata previously discovered.

      if (
        !sameRevision(
          revision,
          detail.revision,
        )
      ) {
        throw new Error(
          'The historical workspace does not match its revision metadata.',
        )
      }

      detailRequest = null

      publish({
        ...state,

        detail: {
          revision: {
            ...detail.revision,
          },

          nodes: detail.nodes.map(
            (node) => ({
              ...node,
            }),
          ),
        },

        detailLoading: false,

        detailError: null,
      })

      return true
    } catch (error) {
      if (
        request.signal.aborted
        || detailRequest !== request
      ) {
        return false
      }

      detailRequest = null

      publish({
        ...state,

        detail: null,

        detailLoading: false,

        detailError: describeError(error),
      })

      return false
    }
  }

  // ==========================================================
  // 8. Clear the selected historical revision
  // ==========================================================

  function clearSelection(): void {
    detailRequest?.abort()

    detailRequest = null

    publish({
      ...state,

      selectedRevision: null,

      detail: null,

      detailLoading: false,

      detailError: null,
    })
  }

  // ==========================================================
  // 9. Public controller interface
  // ==========================================================

  return {
    getSnapshot,

    subscribe,

    refresh,

    loadMore,

    inspect,

    clearSelection,

    cancel,
  }
}

// ============================================================
// 10. React integration
// ============================================================

export function useResearchRevisionHistory(
  projectId: string,

  catalog: RevisionHistoryCatalog =
    researchRevisionCatalog,

  reader: RevisionHistoryReader =
    researchWorkspaceHistory,
) {
  const controller = useMemo(
    () =>
      createResearchRevisionHistory(
        projectId,
        catalog,
        reader,
      ),

    [
      projectId,
      catalog,
      reader,
    ],
  )

  const state = useSyncExternalStore(
    controller.subscribe,

    controller.getSnapshot,

    controller.getSnapshot,
  )

  useEffect(() => {
    void controller.refresh()

    return () => {
      controller.cancel()
    }
  }, [controller])

  return {
    ...state,

    refresh:
      controller.refresh,

    loadMore:
      controller.loadMore,

    inspect:
      controller.inspect,

    clearSelection:
      controller.clearSelection,
  }
}

export type ResearchRevisionHistory =
  ReturnType<typeof useResearchRevisionHistory>
import {
  useEffect,
  useState,
} from 'react'

import {
  findResearchBlueprint,
  getResearchBlueprintIdentity,
  researchBlueprintCatalog,
} from '../api/researchBlueprintCatalog'

import type {
  ResearchBlueprintCatalog,
  ResearchBlueprintIdentity,
} from '../api/researchBlueprintCatalog'

import type {
  ResearchBlueprintResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Public catalog state
// ============================================================

export type BlueprintCatalogState =
  | {
      status: 'idle'
    }
  | {
      status: 'loading'
    }
  | {
      status: 'ready'
      items: ResearchBlueprintResponse[]
    }
  | {
      status: 'error'
      message: string
    }

type CompletedRequest = {
  request: number

  catalog: ResearchBlueprintCatalog

  state: BlueprintCatalogState
}

// ============================================================
// 2. Research blueprint catalog hook
// ============================================================

export function useResearchBlueprintCatalog(
  enabled: boolean,

  catalog: ResearchBlueprintCatalog =
    researchBlueprintCatalog,
) {
  const [request, setRequest] =
    useState(0)

  const [completed, setCompleted] =
    useState<CompletedRequest | null>(null)

  const [selection, setSelection] =
    useState<ResearchBlueprintIdentity | null>(
      null,
    )

  // ==========================================================
  // 3. Retrieve the authoritative server catalog
  // ==========================================================

  useEffect(() => {
    if (!enabled) {
      return
    }

    const controller =
      new AbortController()

    async function load(): Promise<void> {
      try {
        const items =
          await catalog.listActive(
            controller.signal,
          )

        if (controller.signal.aborted) {
          return
        }

        setCompleted({
          request,

          catalog,

          state: {
            status: 'ready',

            items,
          },
        })
      } catch (exception) {
        if (controller.signal.aborted) {
          return
        }

        setCompleted({
          request,

          catalog,

          state: {
            status: 'error',

            message:
              exception instanceof Error
                ? exception.message
                : 'Unable to load research architectures.',
          },
        })
      }
    }

    void load()

    return () => {
      controller.abort()
    }
  }, [
    enabled,
    request,
    catalog,
  ])

  // ==========================================================
  // 4. Derive current catalog state
  // ==========================================================

  const state: BlueprintCatalogState =
    !enabled
      ? {
          status: 'idle',
        }
      : completed?.request === request
        && completed.catalog === catalog
        ? completed.state
        : {
            status: 'loading',
          }

  const items: ResearchBlueprintResponse[] =
    state.status === 'ready'
      ? state.items
      : []

  // ==========================================================
  // 5. Resolve exact selected blueprint
  // ==========================================================

  const selectedBlueprint:
    ResearchBlueprintResponse | null =
    state.status === 'ready'
    && selection !== null
      ? findResearchBlueprint(
          state.items,

          selection,
        )
      : null

  // ==========================================================
  // 6. Architecture selection
  // ==========================================================

  function select(
    identity: ResearchBlueprintIdentity,
  ): void {
    if (state.status !== 'ready') {
      return
    }

    const blueprint =
      findResearchBlueprint(
        state.items,

        identity,
      )

    if (!blueprint) {
      return
    }

    setSelection(
      getResearchBlueprintIdentity(
        blueprint,
      ),
    )
  }

  function clearSelection(): void {
    setSelection(null)
  }

  // ==========================================================
  // 7. Catalog refresh and retry
  // ==========================================================

  function refresh(): void {
    // Require explicit architecture selection
    // after refreshing the server catalog.

    setSelection(null)

    setRequest(
      (previous) => previous + 1,
    )
  }

  // ==========================================================
  // 8. Project creation availability
  // ==========================================================

  const canCreate =
    state.status === 'ready'
    && selectedBlueprint !== null

  // ==========================================================
  // 9. Public hook interface
  // ==========================================================

  return {
    state,

    items,

    selectedBlueprint,

    canCreate,

    select,

    clearSelection,

    refresh,
  }
}

// ============================================================
// 10. Public hook return type
// ============================================================

export type ResearchBlueprintCatalogState =
  ReturnType<typeof useResearchBlueprintCatalog>
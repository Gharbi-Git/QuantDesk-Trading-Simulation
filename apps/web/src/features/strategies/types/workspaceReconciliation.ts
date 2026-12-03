import {
  researchWorkspaceAdapter,
  areWorkspaceNodesEqual,
} from '../api/researchWorkspaceAdapter'

import type {
  ResearchWorkspaceAdapter,
  ServerWorkspaceSnapshot,
} from '../api/researchWorkspaceAdapter'

import {
  researchWorkspaceHistory,
} from '../api/researchWorkspaceHistory'

import type {
  ResearchWorkspaceHistory,
} from '../api/researchWorkspaceHistory'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import {
  validateResearchDraft,
} from './researchDrafts'

import type {
  ResearchDraft,
} from './researchDrafts'

import {
  mergeResearchWorkspaces,
} from './workspaceMerge'

import type {
  WorkspaceMergeBlocked,
  WorkspaceMergeChoice,
} from './workspaceMerge'

import {
  isValidWorkspace,
} from './workspace'

import type {
  WorkspaceNode,
} from './workspace'

// ============================================================
// 1. Public contracts
// ============================================================

export type ReconciliationSource =
  | {
      kind: 'draft'
      draftId: string
      generation: number
    }
  | {
      kind: 'live-conflict'
    }

export interface ReconciliationSnapshots {
  ownerId: string

  projectId: string

  source: ReconciliationSource

  baseRevisionId: string | null

  baseRevisionNumber: number

  baseNodes: WorkspaceNode[]

  localNodes: WorkspaceNode[]

  server: ServerWorkspaceSnapshot
}

export interface ReconciliationReady {
  status: 'ready'

  baseline: ServerWorkspaceSnapshot

  nodes: WorkspaceNode[]

  dirty: boolean
}

export type ReconciliationResult =
  | ReconciliationReady
  | WorkspaceMergeBlocked

export type ReconciliationWorkspaceReader = Pick<
  ResearchWorkspaceAdapter,
  'load'
>

export type ReconciliationHistoryReader = Pick<
  ResearchWorkspaceHistory,
  'loadRevision'
>

// ============================================================
// 2. Internal helpers
// ============================================================

function fail(message: string): never {
  throw new ResearchApiError(
    0,
    'INVALID_RECONCILIATION',
    message,
  )
}

function sameGuid(
  left: string,
  right: string,
): boolean {
  return left.toLowerCase() === right.toLowerCase()
}

function sameRevision(
  left: string | null,
  right: string | null,
): boolean {
  if (left === null || right === null) {
    return left === right
  }

  return sameGuid(left, right)
}

function cloneNodes(
  nodes: WorkspaceNode[],
): WorkspaceNode[] {
  return nodes.map(
    (node) => ({ ...node }),
  )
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

function assertWorkspace(
  nodes: WorkspaceNode[],
): void {
  if (!isValidWorkspace(nodes)) {
    fail(
      'Reconciliation requires a valid workspace hierarchy.',
    )
  }
}

function assertOwner(
  ownerId: string,
): void {
  if (
    !ownerId
    || ownerId.trim() !== ownerId
  ) {
    fail(
      'An authenticated owner is required.',
    )
  }
}

function assertSnapshot(
  snapshot: ServerWorkspaceSnapshot,
  projectId: string,
): void {
  if (
    !sameGuid(
      snapshot.project.id,
      projectId,
    )
  ) {
    fail(
      'The workspace belongs to another project.',
    )
  }

  assertWorkspace(snapshot.nodes)

  if (snapshot.revision === null) {
    if (
      snapshot.project.currentRevisionId !== null
      || snapshot.project.currentRevisionNumber !== 0
      || snapshot.nodes.length !== 0
    ) {
      fail(
        'The workspace has an inconsistent initial revision.',
      )
    }

    return
  }

  if (
    !sameGuid(
      snapshot.revision.projectId,
      projectId,
    )
    || !sameRevision(
      snapshot.project.currentRevisionId,
      snapshot.revision.id,
    )
    || snapshot.project.currentRevisionNumber
      !== snapshot.revision.revisionNumber
  ) {
    fail(
      'The workspace revision metadata is inconsistent.',
    )
  }
}

function assertRevisionOrder(
  baseId: string | null,
  baseNumber: number,
  current: ServerWorkspaceSnapshot,
): void {
  const currentId =
    current.revision?.id ?? null

  const currentNumber =
    current.revision?.revisionNumber ?? 0

  if (
    !Number.isSafeInteger(baseNumber)
    || baseNumber < 0
    || (baseId === null) !== (baseNumber === 0)
  ) {
    fail(
      'The original revision metadata is invalid.',
    )
  }

  if (baseNumber > currentNumber) {
    fail(
      'The draft base revision is newer than the current server revision.',
    )
  }

  if (
    (baseNumber === currentNumber)
    !== sameRevision(baseId, currentId)
  ) {
    fail(
      'The original and current revision identities are inconsistent.',
    )
  }
}

// ============================================================
// 3. Prepared reconciliation session
// ============================================================

/**
 * A prepared session owns independent snapshots.
 *
 * Resolving choices never writes to the server,
 * modifies the original draft, or changes the
 * active workbench.
 */
export function createReconciliationPlan(
  input: ReconciliationSnapshots,
) {
  assertOwner(input.ownerId)

  assertWorkspace(input.baseNodes)
  assertWorkspace(input.localNodes)

  assertSnapshot(
    input.server,
    input.projectId,
  )

  assertRevisionOrder(
    input.baseRevisionId,
    input.baseRevisionNumber,
    input.server,
  )

  if (
    input.baseRevisionNumber === 0
    && input.baseNodes.length !== 0
  ) {
    fail(
      'A workspace without an original revision must have an empty base.',
    )
  }

  if (
    sameRevision(
      input.baseRevisionId,
      input.server.revision?.id ?? null,
    )
    && !areWorkspaceNodesEqual(
      input.baseNodes,
      input.server.nodes,
    )
  ) {
    fail(
      'The same immutable revision has different source contents.',
    )
  }

  const captured: ReconciliationSnapshots = {
    ownerId: input.ownerId,

    projectId: input.projectId,

    source: {
      ...input.source,
    },

    baseRevisionId:
      input.baseRevisionId,

    baseRevisionNumber:
      input.baseRevisionNumber,

    baseNodes:
      cloneNodes(input.baseNodes),

    localNodes:
      cloneNodes(input.localNodes),

    server:
      cloneSnapshot(input.server),
  }

  function getSnapshots(): ReconciliationSnapshots {
    return {
      ...captured,

      source: {
        ...captured.source,
      },

      baseNodes:
        cloneNodes(captured.baseNodes),

      localNodes:
        cloneNodes(captured.localNodes),

      server:
        cloneSnapshot(captured.server),
    }
  }

  function resolve(
    choices: ReadonlyMap<
      string,
      WorkspaceMergeChoice
    > = new Map(),
  ): ReconciliationResult {
    const result = mergeResearchWorkspaces(
      captured.baseNodes,
      captured.localNodes,
      captured.server.nodes,
      choices,
    )

    if (result.status === 'conflict') {
      return result
    }

    return {
      status: 'ready',

      // The latest observed server revision becomes
      // the proposed new save baseline.
      baseline:
        cloneSnapshot(captured.server),

      nodes:
        cloneNodes(result.nodes),

      dirty:
        !areWorkspaceNodesEqual(
          result.nodes,
          captured.server.nodes,
        ),
    }
  }

  return {
    getSnapshots,
    resolve,
  }
}

export type ReconciliationPlan =
  ReturnType<typeof createReconciliationPlan>

// ============================================================
// 4. Reconciliation service
// ============================================================

export function createWorkspaceReconciliation(
  workspaceReader: ReconciliationWorkspaceReader =
    researchWorkspaceAdapter,

  historyReader: ReconciliationHistoryReader =
    researchWorkspaceHistory,
) {
  // ----------------------------------------------------------
  // Recover a stale IndexedDB draft
  // ----------------------------------------------------------

  async function prepareDraft(
    ownerId: string,
    draft: ResearchDraft,
    signal?: AbortSignal,
  ): Promise<ReconciliationPlan> {
    assertOwner(ownerId)

    // Validation creates an independent draft snapshot
    // before the first asynchronous operation.
    const captured =
      validateResearchDraft(draft)

    if (captured.ownerId !== ownerId) {
      fail(
        'The recovery draft belongs to another account.',
      )
    }

    signal?.throwIfAborted()

    const current = cloneSnapshot(
      await workspaceReader.load(
        captured.projectId,
        signal,
      ),
    )

    signal?.throwIfAborted()

    assertSnapshot(
      current,
      captured.projectId,
    )

    assertRevisionOrder(
      captured.baseRevisionId,
      captured.baseRevisionNumber,
      current,
    )

    let baseNodes: WorkspaceNode[]

    if (captured.baseRevisionId === null) {
      // The original workspace had no saved revision.
      baseNodes = []
    } else if (
      sameRevision(
        captured.baseRevisionId,
        current.revision?.id ?? null,
      )
    ) {
      // No historical request is required when the
      // original revision is still the current one.
      baseNodes = cloneNodes(
        current.nodes,
      )
    } else {
      const historical =
        await historyReader.loadRevision(
          captured.projectId,
          captured.baseRevisionId,
          signal,
        )

      signal?.throwIfAborted()

      if (
        !sameGuid(
          historical.revision.projectId,
          captured.projectId,
        )
        || !sameRevision(
          historical.revision.id,
          captured.baseRevisionId,
        )
        || historical.revision.revisionNumber
          !== captured.baseRevisionNumber
      ) {
        fail(
          'The historical revision does not match the draft base.',
        )
      }

      assertWorkspace(
        historical.nodes,
      )

      baseNodes = cloneNodes(
        historical.nodes,
      )
    }

    return createReconciliationPlan({
      ownerId,

      projectId: captured.projectId,

      source: {
        kind: 'draft',

        draftId: captured.draftId,

        generation: captured.generation,
      },

      baseRevisionId:
        captured.baseRevisionId,

      baseRevisionNumber:
        captured.baseRevisionNumber,

      baseNodes,

      localNodes: captured.nodes,

      server: current,
    })
  }

  // ----------------------------------------------------------
  // Resolve a live optimistic concurrency conflict
  // ----------------------------------------------------------

  async function prepareLiveConflict(
    ownerId: string,
    state: ServerWorkspaceState,
    signal?: AbortSignal,
  ): Promise<ReconciliationPlan> {
    assertOwner(ownerId)

    if (
      state.status !== 'conflict'
      || !state.requiresReload
      || state.baseline === null
    ) {
      fail(
        'An unresolved workspace revision conflict is required.',
      )
    }

    const projectId = state.projectId

    const original =
      cloneSnapshot(state.baseline)

    const localNodes =
      cloneNodes(state.nodes)

    assertSnapshot(
      original,
      projectId,
    )

    assertWorkspace(localNodes)

    signal?.throwIfAborted()

    const current = cloneSnapshot(
      await workspaceReader.load(
        projectId,
        signal,
      ),
    )

    signal?.throwIfAborted()

    // The active controller already retains the
    // original immutable saved baseline.
    // No historical GET request is necessary.

    return createReconciliationPlan({
      ownerId,

      projectId,

      source: {
        kind: 'live-conflict',
      },

      baseRevisionId:
        original.revision?.id ?? null,

      baseRevisionNumber:
        original.revision?.revisionNumber ?? 0,

      baseNodes: original.nodes,

      localNodes,

      server: current,
    })
  }

  return {
    prepareDraft,
    prepareLiveConflict,
  }
}

export type WorkspaceReconciliation =
  ReturnType<typeof createWorkspaceReconciliation>

export const workspaceReconciliation =
  createWorkspaceReconciliation()
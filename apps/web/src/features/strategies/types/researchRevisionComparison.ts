import {
  getNodePath,
  isValidWorkspace,
} from './workspace'

import type {
  WorkspaceNode,
} from './workspace'

import type {
  ResearchWorkspaceRevisionResponse,
} from '../api/researchContracts'

import {
  researchWorkspaceHistory,
} from '../api/researchWorkspaceHistory'

import type {
  HistoricalSnapshot,
  RevisionHistoryReader,
} from '../hooks/useResearchRevisionHistory'

type Revision = ResearchWorkspaceRevisionResponse

export type RevisionChangeKind =
  | 'added'
  | 'deleted'
  | 'modified'
  | 'renamed'
  | 'moved'
  | 'path-changed'
  | 'type-changed'

export interface RevisionChange {
  id: string
  kinds: RevisionChangeKind[]

  before: WorkspaceNode | null
  after: WorkspaceNode | null

  beforePath: string | null
  afterPath: string | null
}

export interface RevisionComparison {
  base: Revision
  target: Revision

  changes: RevisionChange[]

  summary: {
    added: number
    deleted: number
    changed: number
    unchanged: number
  }
}

// ============================================================
// 1. Identity and metadata validation
// ============================================================

function sameId(
  first: string,
  second: string,
): boolean {
  return first.toLowerCase() === second.toLowerCase()
}

function assertComparable(
  base: Revision,
  target: Revision,
): void {
  if (!sameId(base.projectId, target.projectId)) {
    throw new Error(
      'Cannot compare revisions from different projects.',
    )
  }

  if (
    sameId(base.id, target.id)
    || base.revisionNumber === target.revisionNumber
  ) {
    throw new Error(
      'Select two distinct workspace revisions.',
    )
  }
}

function matchesMetadata(
  expected: Revision,
  actual: Revision,
): boolean {
  return (
    sameId(expected.id, actual.id)
    && sameId(expected.projectId, actual.projectId)
    && expected.revisionNumber === actual.revisionNumber
    && expected.formatVersion === actual.formatVersion
    && expected.archiveDigest === actual.archiveDigest
    && expected.compressedSizeBytes === actual.compressedSizeBytes
    && expected.uncompressedSizeBytes === actual.uncompressedSizeBytes
    && expected.entryCount === actual.entryCount
    && Date.parse(expected.createdAtUtc)
      === Date.parse(actual.createdAtUtc)
  )
}

// ============================================================
// 2. Detect changes to an existing node
// ============================================================

function detectChanges(
  before: WorkspaceNode,
  after: WorkspaceNode,
  beforePath: string,
  afterPath: string,
): RevisionChangeKind[] {
  const kinds: RevisionChangeKind[] = []

  if (before.kind !== after.kind) {
    kinds.push('type-changed')
  }

  if (before.name !== after.name) {
    kinds.push('renamed')
  }

  if (before.parentId !== after.parentId) {
    kinds.push('moved')
  }

  if (
    before.kind === 'file'
    && after.kind === 'file'
    && (before.binary !== after.binary || before.content !== after.content)
  ) {
    kinds.push('modified')
  }

  // The node itself may be unchanged while one
  // of its ancestor folders has moved or been renamed.

  if (
    beforePath !== afterPath
    && before.name === after.name
    && before.parentId === after.parentId
  ) {
    kinds.push('path-changed')
  }

  return kinds
}

// ============================================================
// 3. Pure workspace comparison
// ============================================================

export function compareResearchRevisions(
  base: HistoricalSnapshot,
  target: HistoricalSnapshot,
): RevisionComparison {
  assertComparable(
    base.revision,
    target.revision,
  )

  if (
    !isValidWorkspace(base.nodes)
    || !isValidWorkspace(target.nodes)
  ) {
    throw new Error(
      'Cannot compare an invalid historical workspace.',
    )
  }

  const beforeNodes = new Map(
    base.nodes.map((node) => [
      node.id,
      node,
    ]),
  )

  const afterNodes = new Map(
    target.nodes.map((node) => [
      node.id,
      node,
    ]),
  )

  const ids = new Set([
    ...beforeNodes.keys(),
    ...afterNodes.keys(),
  ])

  const changes: RevisionChange[] = []

  const summary = {
    added: 0,
    deleted: 0,
    changed: 0,
    unchanged: 0,
  }

  for (const id of ids) {
    const before =
      beforeNodes.get(id) ?? null

    const after =
      afterNodes.get(id) ?? null

    const beforePath =
      before
        ? getNodePath(base.nodes, before.id)
        : null

    const afterPath =
      after
        ? getNodePath(target.nodes, after.id)
        : null

    let kinds: RevisionChangeKind[]

    if (!before && after) {
      kinds = ['added']

      summary.added++
    } else if (before && !after) {
      kinds = ['deleted']

      summary.deleted++
    } else if (
      before
      && after
      && beforePath !== null
      && afterPath !== null
    ) {
      kinds = detectChanges(
        before,
        after,
        beforePath,
        afterPath,
      )

      if (kinds.length === 0) {
        summary.unchanged++
        continue
      }

      summary.changed++
    } else {
      continue
    }

    changes.push({
      id,

      kinds,

      before:
        before ? { ...before } : null,

      after:
        after ? { ...after } : null,

      beforePath,

      afterPath,
    })
  }

  changes.sort((first, second) => {
    const firstPath =
      first.afterPath ?? first.beforePath ?? ''

    const secondPath =
      second.afterPath ?? second.beforePath ?? ''

    return (
      firstPath.localeCompare(secondPath)
      || first.id.localeCompare(second.id)
    )
  })

  return {
    base: { ...base.revision },

    target: { ...target.revision },

    changes,

    summary,
  }
}

// ============================================================
// 4. Load two immutable revisions
// ============================================================

export async function loadResearchRevisionComparison(
  projectId: string,
  base: Revision,
  target: Revision,
  signal?: AbortSignal,
  reader: RevisionHistoryReader = researchWorkspaceHistory,
): Promise<RevisionComparison> {
  assertComparable(base, target)

  if (
    !sameId(projectId, base.projectId)
    || !sameId(projectId, target.projectId)
  ) {
    throw new Error(
      'The selected revisions do not belong to this project.',
    )
  }

  signal?.throwIfAborted()

  const [before, after] = await Promise.all([
    reader.loadRevision(
      projectId,
      base.id,
      signal,
    ),

    reader.loadRevision(
      projectId,
      target.id,
      signal,
    ),
  ])

  signal?.throwIfAborted()

  if (
    !matchesMetadata(base, before.revision)
    || !matchesMetadata(target, after.revision)
  ) {
    throw new Error(
      'Historical source does not match the selected revision metadata.',
    )
  }

  return compareResearchRevisions(
    before,
    after,
  )
}
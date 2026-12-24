import {
  isValidWorkspace,
} from './workspace'

import type {
  WorkspaceNode,
} from './workspace'

// ============================================================
// 1. Public merge contracts
// ============================================================

export type WorkspaceMergeChoice =
  | 'local'
  | 'server'

export type WorkspaceNodeConflictKind =
  | 'concurrent-add'
  | 'delete-modify'
  | 'modify-delete'
  | 'concurrent-modify'

export interface WorkspaceNodeConflict {
  nodeId: string

  kind: WorkspaceNodeConflictKind

  base: WorkspaceNode | null

  local: WorkspaceNode | null

  server: WorkspaceNode | null
}

export type WorkspaceStructuralConflictKind =
  | 'missing-parent'
  | 'parent-not-folder'
  | 'duplicate-name'
  | 'circular-hierarchy'
  | 'invalid-workspace'

export interface WorkspaceStructuralConflict {
  kind: WorkspaceStructuralConflictKind

  nodeIds: string[]

  message: string
}

export interface WorkspaceMergeSuccess {
  status: 'merged'

  nodes: WorkspaceNode[]
}

export interface WorkspaceMergeBlocked {
  status: 'conflict'

  nodeConflicts: WorkspaceNodeConflict[]

  structuralConflicts: WorkspaceStructuralConflict[]
}

export type WorkspaceMergeResult =
  | WorkspaceMergeSuccess
  | WorkspaceMergeBlocked

// ============================================================
// 2. Node comparison
// ============================================================

function cloneNode(
  node: WorkspaceNode | null,
): WorkspaceNode | null {
  return node === null
    ? null
    : { ...node }
}

/**
 * Compare logical node identity, location, name,
 * kind and exact source content.
 *
 * Null represents a node that does not exist
 * in the corresponding workspace snapshot.
 */
export function areMergeNodesEqual(
  left: WorkspaceNode | null,
  right: WorkspaceNode | null,
): boolean {
  if (
    left === null
    || right === null
  ) {
    return left === right
  }

  if (
    left.id !== right.id
    || left.parentId !== right.parentId
    || left.name !== right.name
    || left.kind !== right.kind
  ) {
    return false
  }

  if (
    left.kind === 'file'
    && right.kind === 'file'
  ) {
    return left.binary === right.binary && left.content === right.content
  }

  return true
}

// ============================================================
// 3. Input validation
// ============================================================

function assertValidInput(
  nodes: WorkspaceNode[],
  label: string,
): void {
  if (!isValidWorkspace(nodes)) {
    throw new Error(
      `The ${label} workspace is invalid.`,
    )
  }
}

function indexNodes(
  nodes: WorkspaceNode[],
): Map<string, WorkspaceNode> {
  return new Map(
    nodes.map(
      (node) => [node.id, node],
    ),
  )
}

// ============================================================
// 4. Classify divergent node changes
// ============================================================

function classifyNodeConflict(
  base: WorkspaceNode | null,
  local: WorkspaceNode | null,
  server: WorkspaceNode | null,
): WorkspaceNodeConflictKind {
  if (base === null) {
    return 'concurrent-add'
  }

  if (local === null) {
    return 'delete-modify'
  }

  if (server === null) {
    return 'modify-delete'
  }

  return 'concurrent-modify'
}

// ============================================================
// 5. Validate merged workspace structure
// ============================================================

/**
 * Individually valid workspace snapshots can produce
 * an invalid hierarchy when merged.
 *
 * Examples:
 *
 * - A folder is deleted on one side while a new
 *   child is created on the other.
 *
 * - Two independent files receive the same name.
 *
 * - Independent folder moves create a cycle.
 *
 * Never repair these cases by silently dropping files
 * or modifying their paths.
 */
export function findWorkspaceStructuralConflicts(
  nodes: WorkspaceNode[],
): WorkspaceStructuralConflict[] {
  const conflicts: WorkspaceStructuralConflict[] =
    []

  const byId = indexNodes(nodes)

  const seenConflicts = new Set<string>()

  function addConflict(
    kind: WorkspaceStructuralConflictKind,
    ids: string[],
    message: string,
  ): void {
    const nodeIds = [
      ...new Set(ids),
    ].sort()

    const key = JSON.stringify([
      kind,
      nodeIds,
    ])

    if (seenConflicts.has(key)) {
      return
    }

    seenConflicts.add(key)

    conflicts.push({
      kind,
      nodeIds,
      message,
    })
  }

  // ----------------------------------------------------------
  // Parent existence and parent kind
  // ----------------------------------------------------------

  for (const node of nodes) {
    if (node.parentId === null) {
      continue
    }

    const parent =
      byId.get(node.parentId)

    if (!parent) {
      addConflict(
        'missing-parent',

        [
          node.id,
          node.parentId,
        ],

        `The parent folder of "${node.name}" no longer exists.`,
      )

      continue
    }

    if (parent.kind !== 'folder') {
      addConflict(
        'parent-not-folder',

        [
          node.id,
          parent.id,
        ],

        `"${node.name}" refers to a parent that is not a folder.`,
      )
    }
  }

  // ----------------------------------------------------------
  // Duplicate sibling names
  // ----------------------------------------------------------

  const siblings =
    new Map<string, WorkspaceNode[]>()

  for (const node of nodes) {
    const key = JSON.stringify([
      node.parentId,
      node.name.toLowerCase(),
    ])

    const existing = siblings.get(key)

    if (existing) {
      existing.push(node)
    } else {
      siblings.set(
        key,
        [node],
      )
    }
  }

  for (const matching of siblings.values()) {
    if (matching.length <= 1) {
      continue
    }

    addConflict(
      'duplicate-name',

      matching.map(
        (node) => node.id,
      ),

      `Multiple items named "${matching[0].name}" occupy the same folder.`,
    )
  }

  // ----------------------------------------------------------
  // Circular folder hierarchy
  // ----------------------------------------------------------

  for (const node of nodes) {
    const path: string[] = []

    const positions =
      new Map<string, number>()

    let current: WorkspaceNode | undefined =
      node

    while (current) {
      const previousPosition =
        positions.get(current.id)

      if (previousPosition !== undefined) {
        addConflict(
          'circular-hierarchy',

          path.slice(previousPosition),

          'The merged folder hierarchy contains a cycle.',
        )

        break
      }

      positions.set(
        current.id,
        path.length,
      )

      path.push(current.id)

      current =
        current.parentId === null
          ? undefined
          : byId.get(current.parentId)
    }
  }

  // ----------------------------------------------------------
  // Final validation against the existing editor model
  // ----------------------------------------------------------

  if (conflicts.length === 0) {
  const nodeIds = nodes.map(
    (node) => node.id,
  )

  if (!isValidWorkspace(nodes)) {
    addConflict(
      'invalid-workspace',

      nodeIds,

      'The merged source does not satisfy the workspace hierarchy rules.',
    )
  }
}

  return conflicts
}

// ============================================================
// 6. Three-way workspace merge
// ============================================================

/**
 * Merge three complete source snapshots:
 *
 * base:
 *   The original server revision from which editing began.
 *
 * local:
 *   The user's unsaved working copy or recovery draft.
 *
 * server:
 *   The latest authoritative server snapshot.
 *
 * choices:
 *   Explicit whole-node decisions supplied by the user.
 *
 * A choice can also resolve a structural conflict involving
 * a previously automatic node decision.
 *
 * Selecting a side where the node does not exist means
 * explicitly selecting its deletion.
 *
 * This function never performs network requests or writes
 * to IndexedDB, localStorage or PostgreSQL.
 */
export function mergeResearchWorkspaces(
  base: WorkspaceNode[],
  local: WorkspaceNode[],
  server: WorkspaceNode[],

  choices: ReadonlyMap<
    string,
    WorkspaceMergeChoice
  > = new Map(),
): WorkspaceMergeResult {
  assertValidInput(base, 'base')
  assertValidInput(local, 'local')
  assertValidInput(server, 'server')

  const baseById = indexNodes(base)
  const localById = indexNodes(local)
  const serverById = indexNodes(server)

  const nodeIds = [
    ...new Set([
      ...baseById.keys(),
      ...localById.keys(),
      ...serverById.keys(),
    ]),
  ].sort()

  const knownIds = new Set(nodeIds)

  // Reject obsolete or invalid user decisions.

  for (const [id, choice] of choices) {
    if (!knownIds.has(id)) {
      throw new Error(
        `Merge choice refers to an unknown node: ${id}.`,
      )
    }

    if (
      choice !== 'local'
      && choice !== 'server'
    ) {
      throw new Error(
        `Invalid merge choice for node: ${id}.`,
      )
    }
  }

  const merged: WorkspaceNode[] = []

  const nodeConflicts: WorkspaceNodeConflict[] =
    []

  // ----------------------------------------------------------
  // Compare each stable node identity
  // ----------------------------------------------------------

  for (const id of nodeIds) {
    const original =
      baseById.get(id) ?? null

    const localNode =
      localById.get(id) ?? null

    const serverNode =
      serverById.get(id) ?? null

    const choice = choices.get(id)

    let selected: WorkspaceNode | null

    if (choice !== undefined) {
      // Explicit user decisions take precedence.
      selected =
        choice === 'local'
          ? localNode
          : serverNode

    } else if (
      areMergeNodesEqual(
        localNode,
        serverNode,
      )
    ) {
      // Both sides agree, including identical deletion.
      selected = localNode

    } else if (
      areMergeNodesEqual(
        localNode,
        original,
      )
    ) {
      // Only the server changed this node.
      selected = serverNode

    } else if (
      areMergeNodesEqual(
        serverNode,
        original,
      )
    ) {
      // Only the local working copy changed this node.
      selected = localNode

    } else {
      // Both sides changed this node differently.
      // No automatic winner is selected.

      nodeConflicts.push({
        nodeId: id,

        kind: classifyNodeConflict(
          original,
          localNode,
          serverNode,
        ),

        base: cloneNode(original),

        local: cloneNode(localNode),

        server: cloneNode(serverNode),
      })

      continue
    }

    if (selected !== null) {
      merged.push({
        ...selected,
      })
    }
  }

  // ----------------------------------------------------------
  // Never expose an incomplete result as a valid workspace
  // ----------------------------------------------------------

  if (nodeConflicts.length > 0) {
    return {
      status: 'conflict',

      nodeConflicts,

      // Structural validation requires all node decisions.
      structuralConflicts: [],
    }
  }

  // ----------------------------------------------------------
  // Validate the complete merged hierarchy
  // ----------------------------------------------------------

  const structuralConflicts =
    findWorkspaceStructuralConflicts(
      merged,
    )

  if (structuralConflicts.length > 0) {
    return {
      status: 'conflict',

      nodeConflicts: [],

      structuralConflicts,
    }
  }

  return {
    status: 'merged',

    nodes: merged,
  }
}
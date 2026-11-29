
import {
  getSubtreeIds,
  validateName,
} from './workspace'

import type {
  WorkspaceNode,
} from './workspace'

export function validateWorkspaceMove(
  nodes: WorkspaceNode[],
  nodeId: string,
  targetParentId: string | null,
): string | null {
  const source = nodes.find(
    (node) => node.id === nodeId,
  )

  if (!source) {
    return 'The selected file or folder no longer exists.'
  }

  // A non-root destination must be a folder.

  if (targetParentId !== null) {
    const destination = nodes.find(
      (node) => node.id === targetParentId,
    )

    if (
      !destination ||
      destination.kind !== 'folder'
    ) {
      return 'The destination must be a folder.'
    }
  }

  // Prevent circular folder hierarchies.

  if (source.kind === 'folder') {
    const descendants = getSubtreeIds(
      nodes,
      source.id,
    )

    if (
      targetParentId !== null &&
      descendants.has(targetParentId)
    ) {
      return 'A folder cannot be moved into itself or one of its descendants.'
    }
  }

  // Moving to the existing directory is a no-op.

  if (source.parentId === targetParentId) {
    return null
  }

  // Reuse the existing name validation.
  // This also prevents duplicate sibling names.

  return validateName(
    nodes,
    targetParentId,
    source.name,
    source.id,
  )
}

export function moveWorkspaceNode(
  nodes: WorkspaceNode[],
  nodeId: string,
  targetParentId: string | null,
): WorkspaceNode[] {
  const error = validateWorkspaceMove(
    nodes,
    nodeId,
    targetParentId,
  )

  if (error) {
    throw new Error(error)
  }

  const source = nodes.find(
    (node) => node.id === nodeId,
  )

  if (
    source?.parentId === targetParentId
  ) {
    return nodes
  }

  // Only the parent relationship changes.
  // IDs, contents and descendants are preserved.

  return nodes.map((node) =>
    node.id === nodeId
      ? {
          ...node,
          parentId: targetParentId,
        }
      : node,
  )
}

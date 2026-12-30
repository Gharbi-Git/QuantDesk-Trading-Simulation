import { insertNativeFileAtPath } from '../types/nativeWorkspaceFiles'
import { encodeServerWorkspaceNodes } from '../api/researchWorkspaceAdapter'
import {
  canEditServerWorkspace,
} from './useServerResearchWorkspace'

import type {
  createServerResearchWorkspace,
  ServerWorkspaceState,
} from './useServerResearchWorkspace'

import type {
  ResearchWorkspace,
} from './useResearchWorkspace'

import {
  getDuplicateName,
  getSubtreeIds,
  isFile,
  validateName,
} from '../types/workspace'

import type {
  NodeKind,
  WorkspaceNode,
} from '../types/workspace'

import {
  moveWorkspaceNode,
} from '../types/workspaceMoves'

// ============================================================
// 1. Server workspace controller boundary
// ============================================================

export type ServerWorkbenchSource = Pick<
  ReturnType<typeof createServerResearchWorkspace>,
  | 'getSnapshot'
  | 'updateNodes'
  | 'save'
>

// ============================================================
// 2. Browser layout namespace
// ============================================================

/**
 * Server-backed projects retain browser-local editor
 * preferences, tabs, groups and cursor positions.
 *
 * Their layout storage must not collide with an existing
 * local project's layout, even if their project IDs match.
 *
 * The actual authenticated owner ID is not changed for
 * authorization, API requests or global preferences.
 */
export function serverWorkbenchLayoutOwnerId(
  ownerId: string,
): string {
  return `server/${ownerId}`
}

// ============================================================
// 3. Dirty file detection
// ============================================================

export function getServerWorkspaceDirtyIds(
  nodes: WorkspaceNode[],
  savedNodes: WorkspaceNode[],
): Set<string> {
  const savedById = new Map(
    savedNodes.map(
      (node) => [node.id, node],
    ),
  )

  const result = new Set<string>()

  for (const node of nodes) {
    const saved = savedById.get(node.id)

    if (
      !saved
      || saved.name !== node.name
      || saved.kind !== node.kind
      || saved.parentId !== node.parentId
    ) {
      result.add(node.id)
      continue
    }

    if (
      isFile(node)
      && isFile(saved)
      && (node.binary !== saved.binary || node.content !== saved.content)
    ) {
      result.add(node.id)
    }
  }

  return result
}

// ============================================================
// 4. Navigation safety
// ============================================================

/**
 * Pending writes require navigation protection even
 * when the current source happens to match the old
 * saved baseline.
 *
 * An uncertain mutation outcome also requires protection
 * until the user explicitly leaves or reconciles.
 */
export function hasServerWorkspacePendingChanges(
  state: ServerWorkspaceState,
): boolean {
  return (
    state.baseline !== null
    && (
      state.dirty
      || state.status === 'saving'
      || state.requiresReload
    )
  )
}

// ============================================================
// 5. Workspace status
// ============================================================

function describeWorkspaceStatus(
  state: ServerWorkspaceState,
): string {
  if (state.status === 'loading') {
    return 'Loading server workspace...'
  }

  if (state.status === 'saving') {
    return 'Saving to server...'
  }

  if (state.status === 'conflict') {
    return 'Revision conflict — reload required'
  }

  if (state.error) {
    return state.error.message
  }

  if (state.requiresReload) {
    return 'Server workspace reconciliation required'
  }

  if (state.dirty) {
    return 'Unsaved server changes'
  }

  const revision =
    state.baseline?.revision

  if (!revision) {
    return 'Workspace has no saved revision'
  }

  return `Saved to server · Revision #${revision.revisionNumber}`
}

// ============================================================
// 6. Common workbench bridge
// ============================================================

/**
 * Adapts the asynchronous server workspace controller
 * to the existing Research Workbench interface.
 *
 * File operations are synchronous updates of the
 * in-memory working copy.
 *
 * Only save() performs an HTTP mutation.
 *
 * All operations use the latest controller state,
 * rather than a potentially outdated render snapshot.
 */
export function createServerWorkbenchWorkspace(
  source: ServerWorkbenchSource,
): ResearchWorkspace {
  const state = source.getSnapshot()

  const savedNodes =
    state.baseline?.nodes ?? []

  function requireEditable(): void {
    if (
      !canEditServerWorkspace(
        source.getSnapshot(),
      )
    ) {
      throw new Error(
        'The server workspace is not ready for editing.',
      )
    }
  }

  // ==========================================================
  // 7. Create files and folders
  // ==========================================================

  function create(
    kind: NodeKind,
    parentId: string | null,
    rawName: string,
  ): string {
    requireEditable()

    const name = rawName.trim()

    const id = crypto.randomUUID()

    source.updateNodes((previous) => {
      const error = validateName(
        previous,
        parentId,
        name,
      )

      if (error) {
        throw new Error(error)
      }

      const node: WorkspaceNode =
        kind === 'file'
          ? {
              id,
              parentId,
              name,
              kind,
              content: '',
            }
          : {
              id,
              parentId,
              name,
              kind,
            }

      return [
        ...previous,
        node,
      ]
    })

    return id
  }

  // ==========================================================
  // 8. Rename a node
  // ==========================================================

  function rename(
    id: string,
    rawName: string,
  ): void {
    requireEditable()

    const name = rawName.trim()

    source.updateNodes((previous) => {
      const node = previous.find(
        (item) => item.id === id,
      )

      if (!node) {
        throw new Error(
          'This item no longer exists.',
        )
      }

      const error = validateName(
        previous,
        node.parentId,
        name,
        id,
      )

      if (error) {
        throw new Error(error)
      }

      if (node.name === name) {
        return previous
      }

      return previous.map(
        (item) =>
          item.id === id
            ? {
                ...item,
                name,
              }
            : item,
      )
    })
  }

  // ==========================================================
  // 9. Update source code
  // ==========================================================

  function updateFile(
    id: string,
    content: string,
  ): void {
    // Ignore editor events during an unavailable workspace
    // state rather than mutating an invalid working copy.
    if (
      !canEditServerWorkspace(
        source.getSnapshot(),
      )
    ) {
      return
    }

    source.updateNodes((previous) => {
      const file = previous.find(
        (node) => node.id === id,
      )

      if (
        !file
        || !isFile(file)
        || file.binary || file.content === content
      ) {
        return previous
      }

      return previous.map(
        (node) =>
          node.id === id && isFile(node)
            ? {
                ...node,
                content,
              }
            : node,
      )
    })
  }

  // ==========================================================
  // 10. Delete a node and its descendants
  // ==========================================================

  function remove(id: string): Set<string> {
    requireEditable()

    let removed = new Set<string>()

    source.updateNodes((previous) => {
      if (
        !previous.some(
          (node) => node.id === id,
        )
      ) {
        return previous
      }

      removed = getSubtreeIds(
        previous,
        id,
      )

      return previous.filter(
        (node) => !removed.has(node.id),
      )
    })

    return removed
  }

  // ==========================================================
  // 11. Duplicate a file
  // ==========================================================

  function duplicate(id: string): string {
    requireEditable()

    const duplicateId = crypto.randomUUID()

    source.updateNodes((previous) => {
      const file = previous.find(
        (node) => node.id === id,
      )

      if (!file || !isFile(file)) {
        throw new Error(
          'Select a file to duplicate.',
        )
      }

      const name = getDuplicateName(
        previous,
        file,
      )

      const error = validateName(
        previous,
        file.parentId,
        name,
      )

      if (error) {
        throw new Error(error)
      }

      return [
        ...previous,
        {
          ...file,
          id: duplicateId,
          name,
        },
      ]
    })

    return duplicateId
  }

  // ==========================================================
  // 12. Move a file or folder
  // ==========================================================

  function move(
    id: string,
    targetParentId: string | null,
  ): boolean {
    requireEditable()

    return source.updateNodes(
      (previous) =>
        moveWorkspaceNode(
          previous,
          id,
          targetParentId,
        ),
    )
  }

  // ==========================================================
  // 13. Public workbench interface
  // ==========================================================

  function importFile(parentId: string | null, name: string, content: string, binary?: true): string {
    requireEditable()
    const id = crypto.randomUUID()
    const changed = source.updateNodes(previous => {
      const error = validateName(previous, parentId, name)
      if (error) throw new Error(error)
      const next: WorkspaceNode[] = [...previous, { id, parentId, name, kind: 'file', content, ...(binary ? { binary } : {}) }]
      // Apply the same wire/byte/hierarchy checks before altering the working copy.
      encodeServerWorkspaceNodes(next)
      return next
    })
    if (!changed) throw new Error('Workspace changed; retry the import.')
    return id
  }

  function importRelativeFile(path: string, content: string, binary?: true): string {
    requireEditable()
    let id = ''
    const changed = source.updateNodes(previous => {
      const inserted = insertNativeFileAtPath(previous, path, {content, ...(binary ? {binary} : {})}, () => crypto.randomUUID())
      encodeServerWorkspaceNodes(inserted.nodes)
      id = inserted.id
      return inserted.nodes
    })
    if (!changed || !id) throw new Error('Workspace changed; retry the import.')
    return id
  }

  function importTree(parentId: string | null, incoming: WorkspaceNode[]): void {
    requireEditable()
    const ids = new Map(incoming.map(node => [node.id, crypto.randomUUID()]))
    const changed = source.updateNodes(previous => {
      if (parentId !== null && !previous.some(n => n.id === parentId && n.kind === 'folder'))
        throw new Error('Selected destination folder no longer exists.')
      const next: WorkspaceNode[] = [...previous, ...incoming.map(node => ({
        ...node, id: ids.get(node.id)!,
        parentId: node.parentId === null ? parentId : ids.get(node.parentId)!,
      }))]
      encodeServerWorkspaceNodes(next)
      return next
    })
    if (!changed) throw new Error('Workspace changed; retry the import.')
  }

  return {
    nodes: state.nodes,

    dirty: state.dirty,

    dirtyIds: getServerWorkspaceDirtyIds(
      state.nodes,
      savedNodes,
    ),

    saveError: state.error?.message ?? null,

    status: describeWorkspaceStatus(state),

    save: source.save,

    isSaving: () =>
      source.getSnapshot().status === 'saving',

    hasPendingChanges: () =>
      hasServerWorkspacePendingChanges(
        source.getSnapshot(),
      ),

    create,
    importFile,
    importRelativeFile,
    importTree,
    rename,
    updateFile,
    remove,
    duplicate,
    move,
  }
}
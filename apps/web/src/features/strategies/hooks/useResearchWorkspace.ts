
import {
  useCallback,
  useEffect,
  useRef,
  useState,
} from 'react'

import {
  getDuplicateName,
  getSubtreeIds,
  isFile,
  validateName,
} from '../types/workspace'
import { moveWorkspaceNode } from '../types/workspaceMoves'
import { defaultFilesPreferences } from '../types/filesPreferences'
import type { FilesPreferences } from '../types/filesPreferences'

import type {
  NodeKind,
  WorkspaceNode,
} from '../types/workspace'
import { workspaceKey } from '../types/projects'

import {
  inMemoryWorkspace,
  loadWorkspaceSnapshot,
  saveWorkspaceSnapshot,
} from '../types/workspacePersistence'

// Access browser storage inside the persistence helper's
// exception handling rather than during argument evaluation.
const browserStorage = {
  getItem: (key: string) => localStorage.getItem(key),
  setItem: (key: string, value: string) =>
    localStorage.setItem(key, value),
  removeItem: (key: string) => localStorage.removeItem(key),
}

export function useResearchWorkspace(
  ownerId: string | null,
  projectId: string,
  autosave: FilesPreferences = defaultFilesPreferences(),
) {
  const storageKey = ownerId
    ? workspaceKey(ownerId, projectId)
    : null

  const [initial] = useState(
    () => ownerId
      ? loadWorkspaceSnapshot(browserStorage, ownerId, projectId)
      : inMemoryWorkspace(),
  )

  const baseline = useRef({
    raw: initial.raw,
    error: initial.error,
  })

  const [nodes, setNodes] = useState(initial.nodes)

  const [savedNodes, setSavedNodes] =
    useState(initial.nodes)

  const [hasStoredWorkspace, setHasStoredWorkspace] =
    useState(initial.stored)

  const [saveError, setSaveError] =
    useState<string | null>(initial.error)

  const dirty = nodes !== savedNodes

  const dirtyIds = new Set(
    nodes
      .filter((node) => {
        const saved = savedNodes.find(
          (item) => item.id === node.id,
        )

        if (!saved) return true

        if (
          saved.name !== node.name ||
          saved.parentId !== node.parentId ||
          saved.kind !== node.kind
        ) {
          return true
        }

        return (
          isFile(node) &&
          isFile(saved) &&
          (node.binary !== saved.binary || node.content !== saved.content)
        )
      })
      .map((node) => node.id),
  )

  const save = useCallback((): boolean => {
    if (!ownerId) {
      setSaveError(
        'Account unavailable. Local saving is disabled.',
      )

      return false
    }

    const result = saveWorkspaceSnapshot(
      browserStorage,
      ownerId,
      projectId,
      baseline.current,
      nodes,
    )

    if (!result.ok) {
      setSaveError(result.error)
      return false
    }

    baseline.current = {
      raw: result.raw,
      error: null,
    }

    setSavedNodes(nodes)
    setHasStoredWorkspace(true)
    setSaveError(null)

    return true
  }, [nodes, ownerId, projectId])

  // Save shortly after the user stops editing.

  useEffect(() => {
    if (!autosave.enabled || saveError) return
    if (!dirty || !storageKey) return

    const timeout = window.setTimeout(() => {
      save()
    }, autosave.delayMs)

    return () => {
      window.clearTimeout(timeout)
    }
  }, [dirty, save,autosave.enabled,
autosave.delayMs, storageKey, saveError])

  // Protect edits that have not yet been saved.

  useEffect(() => {
    if (!dirty) return

    function beforeUnload(event: BeforeUnloadEvent) {
      event.preventDefault()
      event.returnValue = ''
    }

    window.addEventListener(
      'beforeunload',
      beforeUnload,
    )

    return () => {
      window.removeEventListener(
        'beforeunload',
        beforeUnload,
      )
    }
  }, [dirty])

  function create(
    kind: NodeKind,
    parentId: string | null,
    rawName: string,
  ): string {
    const name = rawName.trim()

    const error = validateName(
      nodes,
      parentId,
      name,
    )

    if (error) throw new Error(error)

    const id = crypto.randomUUID()

    const node: WorkspaceNode =
      kind === 'file'
        ? {
            id,
            name,
            parentId,
            kind,
            content: '',
          }
        : {
            id,
            name,
            parentId,
            kind,
          }

    setNodes((previous) => [...previous, node])

    return id
  }

  function rename(id: string, rawName: string) {
    const node = nodes.find(
      (item) => item.id === id,
    )

    if (!node) {
      throw new Error('This item no longer exists.')
    }

    const name = rawName.trim()

    const error = validateName(
      nodes,
      node.parentId,
      name,
      id,
    )

    if (error) throw new Error(error)

    if (node.name === name) return

    setNodes((previous) =>
      previous.map((item) =>
        item.id === id
          ? { ...item, name }
          : item,
      ),
    )
  }

  function updateFile(id: string, content: string) {
    setNodes((previous) => {
      const file = previous.find(
        (node) => node.id === id,
      )

      if (
        !file ||
        !isFile(file) ||
        file.binary || file.content === content
      ) {
        return previous
      }

      return previous.map((node) =>
        node.id === id && isFile(node)
          ? { ...node, content }
          : node,
      )
    })
  }

  function remove(id: string): Set<string> {
    const removed = getSubtreeIds(nodes, id)

    setNodes((previous) =>
      previous.filter(
        (node) => !removed.has(node.id),
      ),
    )

    return removed
  }

  function duplicate(id: string): string {
    const file = nodes.find(
      (node) => node.id === id,
    )

    if (!file || !isFile(file)) {
      throw new Error('Select a file to duplicate.')
    }

    const name = getDuplicateName(nodes, file)

    const error = validateName(
      nodes,
      file.parentId,
      name,
    )

    if (error) throw new Error(error)

    const duplicateId = crypto.randomUUID()

    setNodes((previous) => [
      ...previous,
      {
        ...file,
        id: duplicateId,
        name,
      },
    ])

    return duplicateId
  }

  const status = saveError
    ? saveError
    : !storageKey
      ? 'In-memory workspace'
      : dirty
        ? 'Unsaved changes'
        : hasStoredWorkspace
          ? 'Saved locally'
          : 'Sample workspace'
  function move(
  id: string,
  targetParentId: string | null,
): boolean {
  const next = moveWorkspaceNode(
    nodes,
    id,
    targetParentId,
  )

  if (next === nodes) {
    return false
  }

  setNodes(next)

  return true
}
  return {
  nodes,
  dirty,
  dirtyIds,
  saveError,
  status,
  save,
  create,
  rename,
  updateFile,
  remove,
  duplicate,
  move,
}
}

export type ResearchWorkspace =
  Omit<
    ReturnType<typeof useResearchWorkspace>,
    'save'
  > & {
    save: () => boolean | Promise<boolean>
    importFile?: (parentId: string | null, name: string, content: string, binary?: true) => string
    importRelativeFile?: (path: string, content: string, binary?: true) => string
    importTree?: (parentId: string | null, nodes: WorkspaceNode[]) => void

    /**
     * Server-backed workspaces may have an active
     * asynchronous save operation.
     */
    isSaving?: () => boolean

    /**
     * Read the latest pending-change state.
     *
     * Unlike a render-time dirty flag, this can be
     * checked again after awaiting an HTTP save.
     */
    hasPendingChanges?: () => boolean
  }


import { useEffect, useRef, useState } from 'react'

import type {
  Dispatch,
  FormEvent,
  MouseEvent,
  SetStateAction,
} from 'react'

import {
  ChevronDown,
  ChevronRight,
  FileCode2,
  FilePlus2,
  FileText,
  Folder,
  FolderOpen,
  FolderPlus,
} from 'lucide-react'

import {
  getChildren,
  getNodePath,
  getSubtreeIds,
} from '../../types/workspace'

import type {
  NodeKind,
  WorkspaceNode,
} from '../../types/workspace'

import type {
  ResearchWorkspace,
} from '../../hooks/useResearchWorkspace'

import './workspace-explorer.css'

type Props = {
  projectName: string
  workspace: ResearchWorkspace
  activeFileId: string | null
  expanded: Set<string>
  setExpanded: Dispatch<SetStateAction<Set<string>>>
  rootExpanded: boolean
  setRootExpanded: Dispatch<SetStateAction<boolean>>
  onOpen: (id: string) => void
  onDelete: (id: string) => void
}

type Draft =
  | {
      mode: 'create'
      kind: NodeKind
      parentId: string | null
    }
  | {
      mode: 'rename'
      id: string
    }

type ContextMenu = {
  id: string | null
  x: number
  y: number
}

export function WorkspaceFileIcon({
  name,
}: {
  name: string
}) {
  return name.toLowerCase().endsWith('.py')
    ? <FileCode2 size={16} className="rs-python-icon" />
    : <FileText size={16} className="rs-document-icon" />
}

export function WorkspaceExplorer({
  projectName,
  workspace,
  activeFileId,
  expanded,
  setExpanded,
  rootExpanded,
  setRootExpanded,
  onOpen,
  onDelete,
}: Props) {
  const { nodes } = workspace

  const [selectedId, setSelectedId] =
    useState<string | null>(activeFileId)


  const [draft, setDraft] =
    useState<Draft | null>(null)

  const [name, setName] = useState('')
  const [error, setError] = useState('')
  const [notice, setNotice] = useState('')

  const [menu, setMenu] =
    useState<ContextMenu | null>(null)

  const menuRef = useRef<HTMLDivElement>(null)

  useEffect(() => {
    if (!menu) return

    menuRef.current
      ?.querySelector('button')
      ?.focus()

    function outside(event: PointerEvent) {
      if (
        !menuRef.current?.contains(event.target as Node)
      ) {
        setMenu(null)
      }
    }

    function escape(event: KeyboardEvent) {
      if (event.key === 'Escape') {
        setMenu(null)
      }
    }

    window.addEventListener('pointerdown', outside)
    window.addEventListener('keydown', escape)

    return () => {
      window.removeEventListener('pointerdown', outside)
      window.removeEventListener('keydown', escape)
    }
  }, [menu])

  function expandFolder(id: string) {
    setExpanded((previous) => {
      const next = new Set(previous)

      next.add(id)

      return next
    })
  }

  function toggleFolder(id: string) {
    setExpanded((previous) => {
      const next = new Set(previous)

      if (next.has(id)) {
        next.delete(id)
      } else {
        next.add(id)
      }

      return next
    })
  }

  function selectedParent(): string | null {
    const selected = nodes.find(
      (node) => node.id === selectedId,
    )

    if (!selected) return null

    return selected.kind === 'folder'
      ? selected.id
      : selected.parentId
  }

  function beginCreate(
    kind: NodeKind,
    parentId: string | null,
  ) {
    setMenu(null)
    setNotice('')
    setError('')
    setName(kind === 'file' ? 'untitled.py' : '')
    setRootExpanded(true)

    if (parentId) expandFolder(parentId)

    setDraft({
      mode: 'create',
      kind,
      parentId,
    })
  }

  function beginRename(node: WorkspaceNode) {
    setMenu(null)
    setNotice('')
    setError('')
    setName(node.name)

    setDraft({
      mode: 'rename',
      id: node.id,
    })
  }

  function cancelDraft() {
    setDraft(null)
    setError('')
  }

  function submitDraft(event: FormEvent) {
    event.preventDefault()

    if (!draft) return

    try {
      if (draft.mode === 'create') {
        const id = workspace.create(
          draft.kind,
          draft.parentId,
          name,
        )

        setSelectedId(id)

        if (draft.kind === 'file') {
          onOpen(id)
        } else {
          expandFolder(id)
        }
      } else {
        workspace.rename(draft.id, name)
      }

      setDraft(null)
      setError('')
    } catch (exception) {
      setError(
        exception instanceof Error
          ? exception.message
          : 'Workspace operation failed.',
      )
    }
  }

  function openNode(node: WorkspaceNode) {
    setSelectedId(node.id)

    if (node.kind === 'folder') {
      toggleFolder(node.id)
    } else {
      onOpen(node.id)
    }
  }

  function deleteNode(node: WorkspaceNode) {
    setMenu(null)

    const message = node.kind === 'folder'
      ? `Delete "${node.name}" and all its contents?`
      : `Delete "${node.name}"?`

    if (!window.confirm(message)) return

    const ids = getSubtreeIds(nodes, node.id)

    if (selectedId && ids.has(selectedId)) {
      setSelectedId(null)
    }

    cancelDraft()
    onDelete(node.id)
    setNotice(`${node.name} deleted.`)
  }

  function duplicateNode(node: WorkspaceNode) {
    setMenu(null)

    try {
      const id = workspace.duplicate(node.id)

      setSelectedId(id)
      onOpen(id)
      setNotice('')
    } catch (exception) {
      setNotice(
        exception instanceof Error
          ? exception.message
          : 'Could not duplicate file.',
      )
    }
  }

  async function copyPath(node: WorkspaceNode) {
    setMenu(null)

    try {
      const path = getNodePath(nodes, node.id)

      await navigator.clipboard.writeText(path)

      setNotice('Relative path copied.')
    } catch {
      setNotice('Clipboard access is unavailable.')
    }
  }

  function showMenu(
    event: MouseEvent,
    id: string | null,
  ) {
    event.preventDefault()
    event.stopPropagation()

    setSelectedId(id)

    setMenu({
      id,
      x: Math.max(
        4,
        Math.min(event.clientX, window.innerWidth - 205),
      ),
      y: Math.max(
        4,
        Math.min(event.clientY, window.innerHeight - 220),
      ),
    })
  }

  function renderDraft(depth: number) {
    return (
      <form
        className="rs-tree-draft"
        style={{ paddingLeft: 12 + depth * 16 }}
        onSubmit={submitDraft}
      >
        <input
          autoFocus
          value={name}
          maxLength={120}
          placeholder="Enter a name"
          aria-label="File or folder name"
          aria-invalid={Boolean(error)}
          onFocus={(event) => {
            event.currentTarget.select()
          }}
          onChange={(event) => {
            setName(event.target.value)
            setError('')
          }}
          onKeyDown={(event) => {
            if (event.key === 'Escape') {
              event.preventDefault()
              cancelDraft()
            }
          }}
        />

        {error && (
          <span className="rs-tree-error" role="alert">
            {error}
          </span>
        )}
      </form>
    )
  }

  function renderChildren(
    parentId: string | null,
    depth: number,
  ) {
    return (
      <>
        {draft?.mode === 'create' &&
          draft.parentId === parentId &&
          renderDraft(depth)}

        {getChildren(nodes, parentId).map((node) => {
          const isFolder = node.kind === 'folder'
          const isExpanded = expanded.has(node.id)
          const isActive = node.id === activeFileId
          const isSelected = node.id === selectedId

          return (
            <div key={node.id}>
              {draft?.mode === 'rename' &&
              draft.id === node.id ? (
                renderDraft(depth)
              ) : (
                <button
                  className={[
                    'rs-tree-row',
                    isSelected ? 'rs-tree-selected' : '',
                    isActive ? 'rs-tree-active' : '',
                  ].join(' ')}
                  style={{
                    paddingLeft: 12 + depth * 16,
                  }}
                  title={getNodePath(nodes, node.id)}
                  aria-expanded={
                    isFolder ? isExpanded : undefined
                  }
                  aria-current={
                    isActive ? 'true' : undefined
                  }
                  onClick={() => openNode(node)}
                  onContextMenu={(event) =>
                    showMenu(event, node.id)
                  }
                  onKeyDown={(event) => {
                    if (event.key === 'F2') {
                      event.preventDefault()
                      beginRename(node)
                    }

                    if (event.key === 'Delete') {
                      event.preventDefault()
                      deleteNode(node)
                    }
                  }}
                >
                  {isFolder ? (
                    <>
                      {isExpanded
                        ? <ChevronDown size={14} />
                        : <ChevronRight size={14} />}

                      {isExpanded
                        ? <FolderOpen size={16} />
                        : <Folder size={16} />}
                    </>
                  ) : (
                    <>
                      <span className="rs-tree-indent" />
                      <WorkspaceFileIcon name={node.name} />
                    </>
                  )}

                  <span className="rs-tree-name">
                    {node.name}
                  </span>

                  {workspace.dirtyIds.has(node.id) && (
                    <span
                      className="rs-tree-dirty"
                      title="Unsaved changes"
                    />
                  )}
                </button>
              )}

              {isFolder &&
                isExpanded &&
                renderChildren(node.id, depth + 1)}
            </div>
          )
        })}
      </>
    )
  }

  const menuNode = menu
    ? nodes.find((node) => node.id === menu.id)
    : undefined

  return (
    <div className="rs-workspace-explorer">

      <div className="rs-explorer-heading">
        <span>Explorer</span>

        <div className="rs-explorer-actions">
          <button
            title="New file"
            aria-label="New file"
            onClick={() =>
              beginCreate('file', selectedParent())
            }
          >
            <FilePlus2 size={17} />
          </button>

          <button
            title="New folder"
            aria-label="New folder"
            onClick={() =>
              beginCreate('folder', selectedParent())
            }
          >
            <FolderPlus size={17} />
          </button>
        </div>
      </div>

      <button
        className="rs-tree-root"
        aria-expanded={rootExpanded}
        onClick={() => {
          setSelectedId(null)
          setRootExpanded(!rootExpanded)
        }}
        onContextMenu={(event) =>
          showMenu(event, null)
        }
      >
        {rootExpanded
          ? <ChevronDown size={15} />
          : <ChevronRight size={15} />}

        <FolderOpen size={16} />
        <span>{projectName}</span>
      </button>

      {rootExpanded && (
        <div className="rs-tree-content">
          {renderChildren(null, 0)}
        </div>
      )}

      {notice && (
        <div className="rs-tree-notice" role="status">
          {notice}
        </div>
      )}

      {menu && (
        <div
          ref={menuRef}
          className="rs-context-menu"
          role="group"
          aria-label="Workspace actions"
          style={{
            left: menu.x,
            top: menu.y,
          }}
          onContextMenu={(event) =>
            event.preventDefault()
          }
        >
          {(!menuNode || menuNode.kind === 'folder') && (
            <>
              <button
                onClick={() =>
                  beginCreate('file', menuNode?.id ?? null)
                }
              >
                New file
              </button>

              <button
                onClick={() =>
                  beginCreate('folder', menuNode?.id ?? null)
                }
              >
                New folder
              </button>
            </>
          )}

          {menuNode && (
            <>
              {menuNode.kind === 'file' && (
                <button
                  onClick={() => {
                    onOpen(menuNode.id)
                    setMenu(null)
                  }}
                >
                  Open file
                </button>
              )}

              <button
                onClick={() => beginRename(menuNode)}
              >
                Rename
                <span>F2</span>
              </button>

              {menuNode.kind === 'file' && (
                <button
                  onClick={() => duplicateNode(menuNode)}
                >
                  Duplicate
                </button>
              )}

              <button
                onClick={() => void copyPath(menuNode)}
              >
                Copy relative path
              </button>

              <div className="rs-context-divider" />

              <button
                className="rs-context-delete"
                onClick={() => deleteNode(menuNode)}
              >
                Delete
                <span>Del</span>
              </button>
            </>
          )}
        </div>
      )}
    </div>
  )
}

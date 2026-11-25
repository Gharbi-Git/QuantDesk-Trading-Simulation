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

  const menuRef =
    useRef<HTMLDivElement>(null)

  const draftInputRef =
    useRef<HTMLInputElement>(null)

  const submittingRef = useRef(false)

  useEffect(() => {
    if (!draft) return

    const input = draftInputRef.current

    if (!input) return

    input.focus()

    if (draft.mode === 'rename') {
      input.select()
    }
  }, [draft])

  useEffect(() => {
    if (!menu) return

    menuRef.current
      ?.querySelector('button')
      ?.focus()

    function outside(event: PointerEvent) {
      if (
        event.target instanceof Node &&
        !menuRef.current?.contains(event.target)
      ) {
        setMenu(null)
      }
    }

    function escape(event: KeyboardEvent) {
      if (event.key === 'Escape') {
        setMenu(null)
      }
    }

    window.addEventListener(
      'pointerdown',
      outside,
    )

    window.addEventListener(
      'keydown',
      escape,
    )

    return () => {
      window.removeEventListener(
        'pointerdown',
        outside,
      )

      window.removeEventListener(
        'keydown',
        escape,
      )
    }
  }, [menu])

  useEffect(() => {
    setSelectedId(activeFileId)
  }, [activeFileId])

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
    submittingRef.current = false
    setName('')
    setRootExpanded(true)

    if (parentId) {
      expandFolder(parentId)
    }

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
    submittingRef.current = false
    setName(node.name)

    setDraft({
      mode: 'rename',
      id: node.id,
    })
  }

  function cancelDraft() {
    submittingRef.current = false
    setDraft(null)
    setName('')
    setError('')
  }

  function submitDraft(event: FormEvent) {
    event.preventDefault()
    event.stopPropagation()

    if (!draft || submittingRef.current) {
      return
    }

    const cleanName = name.trim()

    if (!cleanName) {
      setError('A name is required.')
      return
    }

    submittingRef.current = true

    try {
      if (draft.mode === 'create') {
        const id = workspace.create(
          draft.kind,
          draft.parentId,
          cleanName,
        )

        setSelectedId(id)

        if (draft.kind === 'file') {
          onOpen(id)
        } else {
          expandFolder(id)
        }
      } else {
        workspace.rename(
          draft.id,
          cleanName,
        )
      }

      setDraft(null)
      setName('')
      setError('')
      setNotice('')
    } catch (exception) {
      submittingRef.current = false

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

    const message =
      node.kind === 'folder'
        ? `Delete "${node.name}" and all its contents?`
        : `Delete "${node.name}"?`

    if (!window.confirm(message)) {
      return
    }

    const ids = getSubtreeIds(
      nodes,
      node.id,
    )

    if (
      selectedId &&
      ids.has(selectedId)
    ) {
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

  async function copyPath(
    node: WorkspaceNode,
  ) {
    setMenu(null)

    try {
      const path = getNodePath(
        nodes,
        node.id,
      )

      await navigator.clipboard.writeText(path)

      setNotice('Relative path copied.')
    } catch {
      setNotice(
        'Clipboard access is unavailable.',
      )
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
        Math.min(
          event.clientX,
          window.innerWidth - 205,
        ),
      ),
      y: Math.max(
        4,
        Math.min(
          event.clientY,
          window.innerHeight - 220,
        ),
      ),
    })
  }

  function renderDraft(depth: number) {
    const placeholder =
      draft?.mode === 'create'
        ? draft.kind === 'file'
          ? 'Enter filename, e.g. strategy.py'
          : 'Enter folder name'
        : 'Enter new name'

    return (
      <form
        className="rs-tree-draft"
        style={{
          paddingLeft: 12 + depth * 16,
        }}
        onSubmit={submitDraft}
        autoComplete="off"
      >
        <input
          ref={draftInputRef}
          type="text"
          value={name}
          maxLength={120}
          required
          placeholder={placeholder}
          aria-label="File or folder name"
          aria-invalid={Boolean(error)}
          spellCheck={false}
          autoComplete="off"
          autoCorrect="off"
          autoCapitalize="none"
          data-gramm="false"
          data-gramm_editor="false"
          data-enable-grammarly="false"
          onChange={(event) => {
            setName(event.currentTarget.value)
            setError('')
          }}
          onKeyDown={(event) => {
            if (event.nativeEvent.isComposing) {
              return
            }

            if (event.key === 'Escape') {
              event.preventDefault()
              event.stopPropagation()
              cancelDraft()
            }
          }}
        />

        {error && (
          <span
            className="rs-tree-error"
            role="alert"
          >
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

        {getChildren(nodes, parentId).map(
          (node) => {
            const isFolder =
              node.kind === 'folder'

            const isExpanded =
              expanded.has(node.id)

            const isActive =
              node.id === activeFileId

            const isSelected =
              node.id === selectedId

            return (
              <div key={node.id}>
                {draft?.mode === 'rename' &&
                draft.id === node.id ? (
                  renderDraft(depth)
                ) : (
                  <button
                    type="button"
                    className={[
                      'rs-tree-row',
                      isSelected
                        ? 'rs-tree-selected'
                        : '',
                      isActive
                        ? 'rs-tree-active'
                        : '',
                    ].join(' ')}
                    style={{
                      paddingLeft:
                        12 + depth * 16,
                    }}
                    data-node-id={node.id}
                    title={getNodePath(
                      nodes,
                      node.id,
                    )}
                    aria-expanded={
                      isFolder
                        ? isExpanded
                        : undefined
                    }
                    aria-current={
                      isActive
                        ? 'true'
                        : undefined
                    }
                    onClick={() =>
                      openNode(node)
                    }
                    onContextMenu={(event) =>
                      showMenu(
                        event,
                        node.id,
                      )
                    }
                    onKeyDown={(event) => {
                      if (
                        event.nativeEvent.isComposing
                      ) {
                        return
                      }

                      if (event.key === 'F2') {
                        event.preventDefault()
                        event.stopPropagation()

                        if (!event.repeat) {
                          beginRename(node)
                        }

                        return
                      }

                      if (
                        event.key === 'Delete'
                      ) {
                        event.preventDefault()
                        event.stopPropagation()

                        if (!event.repeat) {
                          deleteNode(node)
                        }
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

                        <WorkspaceFileIcon
                          name={node.name}
                        />
                      </>
                    )}

                    <span className="rs-tree-name">
                      {node.name}
                    </span>

                    {workspace.dirtyIds.has(
                      node.id,
                    ) && (
                      <span
                        className="rs-tree-dirty"
                        title="Unsaved changes"
                      />
                    )}
                  </button>
                )}

                {isFolder &&
                  isExpanded &&
                  renderChildren(
                    node.id,
                    depth + 1,
                  )}
              </div>
            )
          },
        )}
      </>
    )
  }

  const menuNode = menu
    ? nodes.find(
        (node) =>
          node.id === menu.id,
      )
    : undefined

  return (
    <div
      className="rs-workspace-explorer"
      data-gramm="false"
      data-gramm_editor="false"
      data-enable-grammarly="false"
      onContextMenu={(event) => {
        const target = event.target

        if (!(target instanceof Element)) {
          return
        }

        const insideInteractive =
          target.closest('.rs-tree-row') ||
          target.closest('.rs-tree-root') ||
          target.closest('.rs-context-menu') ||
          target.closest('.rs-tree-draft') ||
          target.closest('.rs-explorer-actions')

        if (insideInteractive) {
          return
        }

        showMenu(event as unknown as MouseEvent, null)
      }}
    >
      <div className="rs-explorer-heading">
        <span>Explorer</span>

        <div className="rs-explorer-actions">
          <button
            type="button"
            title="New file"
            aria-label="New file"
            onClick={() =>
              beginCreate(
                'file',
                selectedParent(),
              )
            }
          >
            <FilePlus2 size={17} />
          </button>

          <button
            type="button"
            title="New folder"
            aria-label="New folder"
            onClick={() =>
              beginCreate(
                'folder',
                selectedParent(),
              )
            }
          >
            <FolderPlus size={17} />
          </button>
        </div>
      </div>

      <button
        type="button"
        className="rs-tree-root"
        aria-expanded={rootExpanded}
        onClick={() => {
          setSelectedId(null)
          setRootExpanded(
            (previous) => !previous,
          )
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
        <div
          className="rs-tree-notice"
          role="status"
        >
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
          {(!menuNode ||
            menuNode.kind === 'folder') && (
            <>
              <button
                type="button"
                onClick={() =>
                  beginCreate(
                    'file',
                    menuNode?.id ?? null,
                  )
                }
              >
                New file
              </button>

              <button
                type="button"
                onClick={() =>
                  beginCreate(
                    'folder',
                    menuNode?.id ?? null,
                  )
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
                  type="button"
                  onClick={() => {
                    onOpen(menuNode.id)
                    setMenu(null)
                  }}
                >
                  Open file
                </button>
              )}

              <button
                type="button"
                onClick={() =>
                  beginRename(menuNode)
                }
              >
                Rename
                <span>F2</span>
              </button>

              {menuNode.kind === 'file' && (
                <button
                  type="button"
                  onClick={() =>
                    duplicateNode(menuNode)
                  }
                >
                  Duplicate
                </button>
              )}

              <button
                type="button"
                onClick={() =>
                  void copyPath(menuNode)
                }
              >
                Copy relative path
              </button>

              <div className="rs-context-divider" />

              <button
                type="button"
                className="rs-context-delete"
                onClick={() =>
                  deleteNode(menuNode)
                }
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
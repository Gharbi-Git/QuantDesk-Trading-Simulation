import { NativeFilePreview } from '../editor/NativeFilePreview'


import { useState } from 'react'

import type {
  DragEvent,
} from 'react'

import {
  FileCode2,
  FolderOpen,
  Pin,
  Play,
  Search,
  X,
} from 'lucide-react'

import {
  SessionPythonEditor,
} from '../editor/SessionPythonEditor'

import {
  WorkspaceFileIcon,
} from '../explorer/WorkspaceExplorer'

import {
  getNodePath,
  isFile,
} from '../../types/workspace'

import { isRunnablePythonFile } from '../../types/executionActions'

import type {
  WorkspaceNode,
} from '../../types/workspace'

import type {
  EditorCursor,
  EditorNavigation,
  DropSide,
} from '../../types/editorTabs'

import type {
  EditorGroup,
  GroupId,
} from '../../types/editorGroups'

export type TabDrag = {
  groupId: GroupId
  fileId: string
}

export type GroupTabMenu = {
  groupId: GroupId
  fileId: string | null
  x: number
  y: number
}

type DropTarget = {
  fileId?: string
  side: DropSide
}

type Props = {
  group: EditorGroup
  groupNumber: number
  active: boolean
  split: boolean
  weight: number

  ownerId: string
  projectId: string
  projectName: string

  nodes: WorkspaceNode[]
  dirtyIds: Set<string>

  drag: TabDrag | null
  navigation: EditorNavigation | null

  onActivate: () => void

  onOpen: (
    id: string,
  ) => void

  onClose: (
    id: string,
  ) => void

  onCloseGroup: () => void
  onRunFile: (id: string) => void

  onMenu: (
    menu: GroupTabMenu,
  ) => void

  onDragStart: (
    drag: TabDrag,
  ) => void

  onDragEnd: () => void

  onDropTab: (
    drag: TabDrag,
    targetFileId?: string,
    side?: DropSide,
  ) => void

  onChange: (
    id: string,
    content: string,
  ) => void

  onCursorChange: (
    cursor: EditorCursor,
  ) => void

  onNavigationHandled: (
    navigation: EditorNavigation,
  ) => void

  onRegisterFocus: (
    focus: (() => void) | null,
  ) => void

  onShowExplorer: () => void
  onQuickOpen: () => void
}

export function EditorGroupPane({
  group,
  groupNumber,
  active,
  split,
  weight,
  ownerId,
  projectId,
  projectName,
  nodes,
  dirtyIds,
  drag,
  navigation,
  onActivate,
  onOpen,
  onClose,
  onCloseGroup,
  onRunFile,
  onMenu,
  onDragStart,
  onDragEnd,
  onDropTab,
  onChange,
  onCursorChange,
  onNavigationHandled,
  onRegisterFocus,
  onShowExplorer,
  onQuickOpen,
}: Props) {
  // Current drag destination.

  const [dropTarget, setDropTarget] =
    useState<DropTarget | null>(null)

  // Shared workspace files.

  const files =
    nodes.filter(isFile)

  const currentFile = files.find(
    (file) =>
      file.id === group.activeFileId,
  )

  const pinned =
    new Set(group.meta.pinnedIds)

  // Resolve the tab under the mouse
  // during drag-and-drop.

  function destination(
    event: DragEvent<HTMLElement>,
  ): DropTarget {
    const target = event.target

    const tab =
      target instanceof Element
        ? target.closest<HTMLElement>(
            '[data-file-id]',
          )
        : null

    // Dropping outside the tab strip
    // moves the file into the group.

    if (!tab?.dataset.fileId) {
      return {
        side: 'after',
      }
    }

    const bounds =
      tab.getBoundingClientRect()

    return {
      fileId:
        tab.dataset.fileId,

      side:
        event.clientX <
          bounds.left + bounds.width / 2
          ? 'before'
          : 'after',
    }
  }

  // Validate same-group drag operations.
  //
  // Pinned and unpinned tabs remain
  // in separate ordering groups.

  function canDrop(
    source: TabDrag,
    target: DropTarget,
  ): boolean {
    if (source.groupId !== group.id) {
      return true
    }

    if (
      !target.fileId ||
      target.fileId === source.fileId
    ) {
      return false
    }

    return (
      pinned.has(source.fileId) ===
      pinned.has(target.fileId)
    )
  }

  return (
    <section
      className={[
        'rs-editor-group',

        active
          ? 'rs-group-active'
          : '',

        drag &&
        dropTarget &&
        !dropTarget.fileId
          ? 'rs-group-drop-target'
          : '',
      ].join(' ')}
      style={{
        flex: `${weight} 1 0`,
      }}
      aria-label={`Editor group ${groupNumber}`}

      // Clicking or focusing anything inside
      // this pane activates its editor group.

      onPointerDownCapture={onActivate}
      onFocusCapture={onActivate}

      // Handle tab drag-and-drop before
      // Monaco receives the event.

      onDragOverCapture={(event) => {
        if (!drag) return

        event.preventDefault()
        event.stopPropagation()

        const target =
          destination(event)

        if (!canDrop(drag, target)) {
          event.dataTransfer.dropEffect =
            'none'

          setDropTarget(null)

          return
        }

        event.dataTransfer.dropEffect =
          'move'

        setDropTarget((previous) =>
          previous &&
          previous.fileId === target.fileId &&
          previous.side === target.side
            ? previous
            : target,
        )
      }}

      onDragLeave={(event) => {
        const related =
          event.relatedTarget

        // Moving between descendants
        // does not leave the editor group.

        if (
          related instanceof Node &&
          event.currentTarget.contains(
            related,
          )
        ) {
          return
        }

        setDropTarget(null)
      }}

      onDropCapture={(event) => {
        if (!drag) return

        event.preventDefault()
        event.stopPropagation()

        const target =
          destination(event)

        if (canDrop(drag, target)) {
          onDropTab(
            drag,
            target.fileId,
            target.side,
          )
        } else {
          onDragEnd()
        }

        setDropTarget(null)
      }}
    >
      {/* Independent group tab strip */}

      <div className="rs-group-tabbar">

        <div
          className="rs-tabs"
          onContextMenu={(event) => {
            event.preventDefault()
            event.stopPropagation()

            const target =
              event.target

            const tab =
              target instanceof Element
                ? target.closest<HTMLElement>(
                    '[data-file-id]',
                  )
                : null

            onActivate()

            onMenu({
              groupId:
                group.id,

              fileId:
                tab?.dataset.fileId ?? null,

              x:
                event.clientX,

              y:
                event.clientY,
            })
          }}
        >
          {group.tabs.map((id) => {
            const file = files.find(
              (item) => item.id === id,
            )

            if (!file) {
              return null
            }

            const isDragging =
              drag?.groupId === group.id &&
              drag.fileId === id

            const isPinned =
              pinned.has(id)

            const isDropTarget =
              Boolean(
                drag &&
                dropTarget?.fileId === id,
              )

            return (
              <div
                key={id}
                data-file-id={id}
                draggable

                className={[
                  'rs-tab',

                  group.activeFileId === id
                    ? 'rs-tab-active'
                    : '',

                  isPinned
                    ? 'rs-tab-pinned'
                    : '',

                  isDragging
                    ? 'rs-tab-dragging'
                    : '',

                  isDropTarget && dropTarget
                    ? `rs-tab-drop-${dropTarget.side}`
                    : '',
                ].join(' ')}

                // Start dragging an editor tab.

                onDragStart={(event) => {
                  event.stopPropagation()

                  setDropTarget(null)

                  event.dataTransfer.effectAllowed =
                    'move'

                  event.dataTransfer.setData(
                    'application/x-quantdesk-editor-tab',
                    JSON.stringify({
                      groupId: group.id,
                      fileId: id,
                    }),
                  )

                  onDragStart({
                    groupId:
                      group.id,

                    fileId:
                      id,
                  })
                }}

                onDragEnd={() => {
                  setDropTarget(null)

                  onDragEnd()
                }}

                // Prevent browser autoscroll
                // when middle-clicking a tab.

                onMouseDown={(event) => {
                  if (event.button === 1) {
                    event.preventDefault()
                  }
                }}

                // Middle-click closes this view,
                // not the underlying file.

                onAuxClick={(event) => {
                  if (event.button === 1) {
                    event.preventDefault()

                    onClose(id)
                  }
                }}
              >
                {/* File tab */}

                <button
                  type="button"
                  className="rs-tab-name"
                  title={getNodePath(
                    nodes,
                    id,
                  )}
                  aria-label={`Open ${file.name}`}
                  onClick={() => {
                    onActivate()
                    onOpen(id)
                  }}
                >
                  <WorkspaceFileIcon
                    name={file.name}
                  />

                  <span
                    className="rs-tab-filename"
                    translate="no"
                  >
                    {file.name}
                  </span>

                  {/* Pinned tab indicator */}

                  {isPinned && (
                    <Pin
                      size={12}
                      className="rs-tab-pin-icon"
                      aria-label="Pinned tab"
                    />
                  )}

                  {/* Unsaved file indicator */}

                  {dirtyIds.has(id) && (
                    <span
                      className="rs-tab-dirty"
                      title="Unsaved changes"
                    />
                  )}
                </button>

                {/* Close individual tab */}

                <button
                  type="button"
                  className="rs-tab-close"
                  onClick={() => onClose(id)}
                  title={`Close ${file.name}`}
                  aria-label={`Close ${file.name}`}
                >
                  <X size={14} />
                </button>
              </div>
            )
          })}
        </div>

        {/* Close the entire editor group.
            Its tabs merge into the survivor. */}

        {split && (
          <button
            type="button"
            className="rs-group-close"
            title="Close group and merge its tabs"
            aria-label={`Close editor group ${groupNumber}`}
            onClick={onCloseGroup}
          >
            <X size={15} />
          </button>
        )}
      </div>

      {/* Independent file breadcrumb */}

      {currentFile && (
        <div className="rs-breadcrumb">

          <span translate="no">
            {projectName}
          </span>

          <span>/</span>

          <WorkspaceFileIcon
            name={currentFile.name}
          />

          <span
            className="rs-breadcrumb-path"
            translate="no"
          >
            {getNodePath(nodes, currentFile.id)}
          </span>

          {isRunnablePythonFile(currentFile) && (
            <button
              type="button"
              className="rs-icon-button rs-editor-run"
              title="Run committed Python file"
              aria-label={'Run ' + currentFile.name}
              onClick={() => onRunFile(currentFile.id)}
            >
              <Play size={14} />
            </button>
          )}

        </div>
      )}

      {/* Independent Monaco editor view */}

      <div
        className="rs-editor"
        translate="no"
        data-gramm="false"
        data-gramm_editor="false"
        data-enable-grammarly="false"
      >
        {currentFile?.binary ? (<NativeFilePreview file={currentFile}/>) : currentFile ? (
          <SessionPythonEditor
            key={currentFile.id}
            ownerId={ownerId}
            projectId={projectId}
            groupId={group.id}
            fileId={currentFile.id}
            filename={currentFile.name}
            value={currentFile.content}

            navigation={navigation}

            onNavigationHandled={
              onNavigationHandled
            }

            onCursorChange={
              onCursorChange
            }

            onFocus={
              onActivate
            }

            onRegisterFocus={
              onRegisterFocus
            }

            onChange={(content) =>
              onChange(
                currentFile.id,
                content,
              )
            }
          />
        ) : (
          // Empty editor group.

          <div className="rs-empty-editor">

            <FileCode2
              size={40}
              strokeWidth={1}
            />

            <p>No file is open.</p>

            <button
              type="button"
              className="rs-tool-button"
              onClick={() => {
                onActivate()
                onShowExplorer()
              }}
            >
              <FolderOpen size={16} />

              Open explorer
            </button>

            <button
              type="button"
              className="rs-tool-button"
              onClick={() => {
                onActivate()
                onQuickOpen()
              }}
            >
              <Search size={16} />

              Quick open file
            </button>

          </div>
        )}
      </div>
    </section>
  )
}

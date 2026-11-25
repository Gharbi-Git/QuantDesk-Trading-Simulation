
import {
  useCallback,
  useEffect,
  useRef,
  useState,
} from 'react'

import {
  ArrowLeft,
  ChartLine,
  Command,
  FileCode2,
  Files,
  FolderOpen,
  Maximize2,
  Minimize2,
  PanelBottom,
  PanelLeft,
  Pin,
  Play,
  Save,
  Search,
  SquareTerminal,
  X,
} from 'lucide-react'

import { CommandPalette } from '../components/commands/CommandPalette'

import { EditorTabMenu } from '../components/workbench/EditorTabMenu'
import type { TabMenuPosition } from '../components/workbench/EditorTabMenu'

import { GoToLineDialog } from '../components/workbench/GoToLineDialog'

import {
  getAdjacentTab,
  resolveWorkbenchShortcut,
  shouldBlockBrowserShortcut,
  workbenchCommands,
} from '../types/commands'

import type {
  PaletteMode,
  WorkbenchAction,
} from '../types/commands'

import {
  emptyTabState,
  getActiveAfterClose,
  getAncestorFolderIds,
  getClosableTabs,
  getReopenCandidate,
  loadEditorTabs,
  moveEditorTab,
  orderEditorTabs,
  recordClosedTabs,
  recordOpenedTab,
  removeDeletedTabs,
  saveEditorTabs,
  togglePinnedTab,
} from '../types/editorTabs'

import type {
  DropSide,
  EditorCursor,
  EditorNavigation,
  EditorPosition,
} from '../types/editorTabs'

import { SessionPythonEditor } from '../components/editor/SessionPythonEditor'

import { useWorkbenchSession } from '../hooks/useWorkbenchSession'

import {
  WorkspaceExplorer,
  WorkspaceFileIcon,
} from '../components/explorer/WorkspaceExplorer'

import { ResizeHandle } from '../components/workbench/ResizeHandle'
import { useResearchWorkspace } from '../hooks/useResearchWorkspace'

import {
  getNodePath,
  isFile,
} from '../types/workspace'

import type {
  ResearchProject,
} from '../types/projects'

import './research-studio.css'
import '../components/workbench/advanced-editor.css'

type Activity = 'explorer' | 'search'
type BottomPanel = 'output' | 'terminal'

type ResearchWorkbenchProps = {
  ownerId: string
  project: ResearchProject
  onExit: () => void
}

type DropTarget = {
  id: string
  side: DropSide
}

export default function ResearchWorkbenchPage({
  ownerId,
  project,
  onExit,
}: ResearchWorkbenchProps) {
  const workspace = useResearchWorkspace(
    ownerId,
    project.id,
  )

  const files = workspace.nodes.filter(isFile)

  // Persistent workbench session

  const {
    openTabs,
    setOpenTabs,
    activeFileId,
    setActiveFileId,
    activity,
    setActivity,
    expanded,
    setExpanded,
    rootExpanded,
    setRootExpanded,
    sidebarVisible,
    setSidebarVisible,
    outputVisible,
    setOutputVisible,
    sidebarWidth,
    setSidebarWidth,
    outputHeight,
    setOutputHeight,
    sessionSaveFailed,
  } = useWorkbenchSession(
    ownerId,
    project.id,
    workspace.nodes,
  )

  // Persistent editor tab metadata

  const [tabState, setTabState] =
    useState(() => {
      try {
        return loadEditorTabs(
          localStorage,
          ownerId,
          project.id,
          files.map((file) => file.id),
          openTabs,
        )
      } catch {
        return emptyTabState()
      }
    })

  const [
    tabStateSaveFailed,
    setTabStateSaveFailed,
  ] = useState(false)

  useEffect(() => {
    try {
      const saved = saveEditorTabs(
        localStorage,
        ownerId,
        project.id,
        tabState,
      )

      setTabStateSaveFailed(!saved)
    } catch {
      setTabStateSaveFailed(true)
    }
  }, [
    ownerId,
    project.id,
    tabState,
  ])

  // Temporary interface state

  const [focusMode, setFocusMode] =
    useState(false)

  const [bottomPanel, setBottomPanel] =
    useState<BottomPanel>('output')

  const [searchQuery, setSearchQuery] =
    useState('')

  const [paletteMode, setPaletteMode] =
    useState<PaletteMode | null>(null)

  const [tabMenu, setTabMenu] =
    useState<TabMenuPosition | null>(null)

  const [goToLineOpen, setGoToLineOpen] =
    useState(false)

  const [navigation, setNavigation] =
    useState<EditorNavigation | null>(null)

  const [cursor, setCursor] =
    useState<EditorCursor | null>(null)

  const [revealRequest, setRevealRequest] =
    useState<{ id: string } | null>(null)

  const [draggedTabId, setDraggedTabId] =
    useState<string | null>(null)

  const [dropTarget, setDropTarget] =
    useState<DropTarget | null>(null)

  const searchInputRef =
    useRef<HTMLInputElement>(null)

  const explorerRef =
    useRef<HTMLElement>(null)

  // Derived workbench state

  const currentFile = files.find(
    (file) => file.id === activeFileId,
  )

  const showSidebar =
    sidebarVisible && !focusMode

  const showOutput =
    outputVisible && !focusMode

  const visibleTabs = orderEditorTabs(
    openTabs.filter(
      (id) => files.some(
        (file) => file.id === id,
      ),
    ),
    tabState.pinnedIds,
  )

  const pinnedIds =
    new Set(tabState.pinnedIds)

  const reopenCandidate =
    getReopenCandidate(
      tabState,
      files.map((file) => file.id),
      visibleTabs,
    )

  const displayedCursor =
    cursor?.fileId === activeFileId
      ? cursor
      : null

  const lineCount = currentFile
    ? currentFile.content
        .split(/\r\n|\r|\n/).length
    : 1

  // Command palette entries

  const availableCommands =
    workbenchCommands.filter((command) => {
      switch (command.id) {
        case 'close-tab':
        case 'go-to-line':
        case 'reveal-file':
        case 'toggle-pin':
          return Boolean(currentFile)

        case 'next-tab':
        case 'previous-tab':
          return visibleTabs.length > 1

        case 'reopen-tab':
          return Boolean(reopenCandidate)

        case 'close-right':
          return getClosableTabs(
            visibleTabs,
            tabState.pinnedIds,
            'right',
            activeFileId ?? undefined,
          ).length > 0

        default:
          return true
      }
    })

  const quickOpenFiles = files
    .map((file) => ({
      id: file.id,
      label: file.name,
      detail: getNodePath(
        workspace.nodes,
        file.id,
      ),
    }))
    .sort((a, b) =>
      a.detail.localeCompare(b.detail),
    )

  // Workspace search with exact line positions

  const query =
    searchQuery.trim().toLowerCase()

  const searchResults = query
    ? files
        .map((file) => {
          const path = getNodePath(
            workspace.nodes,
            file.id,
          )

          const lines = file.content
            .split(/\r\n|\r|\n/)
            .map((text, index) => {
              const matchIndex =
                text.toLowerCase()
                  .indexOf(query)

              return {
                text,
                number: index + 1,
                column: matchIndex + 1,
                matched: matchIndex >= 0,
              }
            })
            .filter(
              (line) => line.matched,
            )

          return {
            file,
            path,
            lines,
          }
        })
        .filter(
          (result) =>
            result.path.toLowerCase()
              .includes(query) ||
            result.lines.length > 0,
        )
    : []

  // Scroll the revealed file into view after
  // its ancestor folders have been expanded.

  useEffect(() => {
    if (!revealRequest) return

    const frame =
      window.requestAnimationFrame(() => {
        const rows =
          explorerRef.current
            ?.querySelectorAll<HTMLElement>(
              '[data-node-id]',
            )

        if (!rows) return

        const row = Array.from(rows).find(
          (element) =>
            element.dataset.nodeId ===
            revealRequest.id,
        )

        row?.focus({
          preventScroll: true,
        })

        row?.scrollIntoView({
          block: 'nearest',
          inline: 'nearest',
        })
      })

    return () => {
      window.cancelAnimationFrame(frame)
    }
  }, [revealRequest])

  const handleNavigationHandled =
    useCallback(
      (completed: EditorNavigation) => {
        setNavigation((previous) =>
          previous === completed
            ? null
            : previous,
        )
      },
      [],
    )

  // Workbench navigation

  function selectActivity(next: Activity) {
    setFocusMode(false)
    setTabMenu(null)

    if (
      showSidebar &&
      activity === next
    ) {
      setSidebarVisible(false)
      return
    }

    setActivity(next)
    setSidebarVisible(true)
  }

  // Open a file without creating duplicate tabs.

  function openFile(id: string) {
    setNavigation(null)

    if (id !== activeFileId) {
      setCursor(null)
    }

    setOpenTabs((previous) =>
      previous.includes(id)
        ? previous
        : [...previous, id],
    )

    setActiveFileId(id)

    setTabState((previous) =>
      recordOpenedTab(previous, id),
    )
  }

  // Open a file at a precise line and column.

  function navigateTo(
    fileId: string,
    lineNumber: number,
    column = 1,
  ) {
    if (
      !files.some(
        (file) => file.id === fileId,
      )
    ) {
      return
    }

    openFile(fileId)

    setNavigation({
      fileId,
      lineNumber,
      column,
    })
  }

  // Close tabs while preserving the files.

  function closeTabs(ids: string[]) {
    const closing = visibleTabs.filter(
      (id) => ids.includes(id),
    )

    if (closing.length === 0) {
      return
    }

    const closingSet = new Set(closing)

    const nextActive =
      getActiveAfterClose(
        visibleTabs,
        activeFileId,
        closingSet,
      )

    setOpenTabs(
      visibleTabs.filter(
        (id) => !closingSet.has(id),
      ),
    )

    setActiveFileId(nextActive)

    if (nextActive !== activeFileId) {
      setCursor(null)
      setNavigation(null)
    }

    // The active file takes priority when
    // reopening a group of closed tabs.

    const history = [
      ...(
        activeFileId &&
        closingSet.has(activeFileId)
          ? [activeFileId]
          : []
      ),

      ...closing
        .filter(
          (id) => id !== activeFileId,
        )
        .reverse(),
    ]

    setTabState((previous) =>
      recordClosedTabs(
        previous,
        history,
      ),
    )

    setTabMenu(null)
  }

  function closeTab(id: string) {
    // Explicit closing is allowed for pinned tabs.
    closeTabs([id])
  }

  function closeOtherTabs(id: string) {
    closeTabs(
      getClosableTabs(
        visibleTabs,
        tabState.pinnedIds,
        'others',
        id,
      ),
    )

    if (visibleTabs.includes(id)) {
      openFile(id)
    }
  }

  function closeTabsToRight(id: string) {
    closeTabs(
      getClosableTabs(
        visibleTabs,
        tabState.pinnedIds,
        'right',
        id,
      ),
    )
  }

  function closeAllTabs() {
    closeTabs(
      getClosableTabs(
        visibleTabs,
        tabState.pinnedIds,
        'all',
      ),
    )
  }

  function reopenClosedTab() {
    if (reopenCandidate) {
      openFile(reopenCandidate)
    }
  }

  function togglePin(id: string) {
    if (!visibleTabs.includes(id)) {
      return
    }

    const next = togglePinnedTab(
      tabState,
      id,
    )

    setTabState(next)

    setOpenTabs(
      orderEditorTabs(
        visibleTabs,
        next.pinnedIds,
      ),
    )
  }

  // Reveal any existing file in Explorer.

  function revealFile(id: string) {
    if (
      !files.some(
        (file) => file.id === id,
      )
    ) {
      return
    }

    openFile(id)

    const ancestors =
      getAncestorFolderIds(
        workspace.nodes,
        id,
      )

    setExpanded((previous) =>
      new Set([
        ...previous,
        ...ancestors,
      ]),
    )

    setRootExpanded(true)
    setFocusMode(false)
    setActivity('explorer')
    setSidebarVisible(true)

    setRevealRequest({ id })
  }

  // Create a file from the editor tab menu.

  function createFileFromTabMenu(
    rawName: string,
  ) {
    const name = rawName.trim()

    if (!name) {
      throw new Error(
        'A filename is required.',
      )
    }

    const target = files.find(
      (file) =>
        file.id === tabMenu?.fileId,
    )

    const id = workspace.create(
      'file',
      target?.parentId ?? null,
      name,
    )

    setRootExpanded(true)

    if (target) {
      const ancestors =
        getAncestorFolderIds(
          workspace.nodes,
          target.id,
        )

      setExpanded((previous) =>
        new Set([
          ...previous,
          ...ancestors,
        ]),
      )
    }

    setFocusMode(false)
    setActivity('explorer')
    setSidebarVisible(true)

    openFile(id)
  }

  // Delete files or folders and clean their
  // corresponding editor-tab metadata.

  function deleteNode(id: string) {
    const removed =
      workspace.remove(id)

    const nextActive =
      getActiveAfterClose(
        visibleTabs,
        activeFileId,
        removed,
      )

    setOpenTabs(
      visibleTabs.filter(
        (tab) => !removed.has(tab),
      ),
    )

    setActiveFileId(nextActive)

    setExpanded((previous) =>
      new Set(
        [...previous].filter(
          (folderId) =>
            !removed.has(folderId),
        ),
      ),
    )

    setTabState((previous) =>
      removeDeletedTabs(
        previous,
        removed,
      ),
    )

    if (nextActive !== activeFileId) {
      setCursor(null)
      setNavigation(null)
    }

    setTabMenu(null)
  }

  // Drag-and-drop tab management

  function canDropOn(
    sourceId: string,
    targetId: string,
  ) {
    return (
      sourceId !== targetId &&
      pinnedIds.has(sourceId) ===
        pinnedIds.has(targetId)
    )
  }

  function clearTabDrag() {
    setDraggedTabId(null)
    setDropTarget(null)
  }

  // Return to the project manager.

  function exitStudio() {
    if (
      workspace.dirty &&
      !workspace.save()
    ) {
      if (
        !window.confirm(
          'Your changes could not be saved. Leave anyway?',
        )
      ) {
        return
      }
    }

    setTabMenu(null)
    setPaletteMode(null)
    setGoToLineOpen(false)

    onExit()
  }

  // Workbench commands

  function executeAction(
    action: WorkbenchAction,
  ) {
    switch (action) {
      case 'commands':
        setTabMenu(null)
        setGoToLineOpen(false)
        setPaletteMode('commands')
        break

      case 'quick-open':
        setTabMenu(null)
        setGoToLineOpen(false)
        setPaletteMode('files')
        break

      case 'save':
        workspace.save()
        break

      case 'search':
        setFocusMode(false)
        setActivity('search')
        setSidebarVisible(true)

        window.requestAnimationFrame(() => {
          searchInputRef.current?.focus()
        })

        break

      case 'sidebar':
        setFocusMode(false)
        setSidebarVisible(!showSidebar)
        break

      case 'output':
        setFocusMode(false)
        setOutputVisible(!showOutput)
        break

      case 'terminal':
        setFocusMode(false)

        if (
          showOutput &&
          bottomPanel === 'terminal'
        ) {
          setOutputVisible(false)
        } else {
          setBottomPanel('terminal')
          setOutputVisible(true)
        }

        break

      case 'focus':
        setFocusMode(
          (previous) => !previous,
        )
        break

      case 'close-tab':
        if (activeFileId) {
          closeTab(activeFileId)
        }
        break

      case 'next-tab':
      case 'previous-tab': {
        const nextId = getAdjacentTab(
          visibleTabs,
          activeFileId,
          action === 'next-tab'
            ? 'next'
            : 'previous',
        )

        if (nextId) {
          openFile(nextId)
        }

        break
      }

      case 'go-to-line':
        if (currentFile) {
          setPaletteMode(null)
          setTabMenu(null)
          setGoToLineOpen(true)
        }
        break

      case 'reveal-file':
        if (activeFileId) {
          revealFile(activeFileId)
        }
        break

      case 'toggle-pin':
        if (activeFileId) {
          togglePin(activeFileId)
        }
        break

      case 'reopen-tab':
        reopenClosedTab()
        break

      case 'close-right':
        if (activeFileId) {
          closeTabsToRight(activeFileId)
        }
        break

      case 'projects':
        exitStudio()
        break
    }
  }

  function pickPaletteItem(id: string) {
    const mode = paletteMode

    setPaletteMode(null)

    if (mode === 'files') {
      if (
        files.some(
          (file) => file.id === id,
        )
      ) {
        openFile(id)
      }

      return
    }

    const command = availableCommands.find(
      (item) => item.id === id,
    )

    if (command) {
      executeAction(command.id)
    }
  }

  function submitGoToLine(
    position: EditorPosition,
  ) {
    if (!currentFile) return

    setGoToLineOpen(false)

    navigateTo(
      currentFile.id,
      position.lineNumber,
      position.column,
    )
  }

  // Keyboard shortcuts and browser protection

  useEffect(() => {
    function keyboardShortcuts(
      event: KeyboardEvent,
    ) {
      if (
        event.isComposing ||
        event.getModifierState('AltGraph')
      ) {
        return
      }

      const action =
        resolveWorkbenchShortcut(event)

      const blocked =
        shouldBlockBrowserShortcut(event)

      function consumeEvent() {
        event.preventDefault()
        event.stopImmediatePropagation()
      }

      if (
        tabMenu &&
        event.key === 'Escape'
      ) {
        consumeEvent()
        setTabMenu(null)
        return
      }

      if (
        paletteMode ||
        tabMenu ||
        goToLineOpen
      ) {
        if (action === 'save') {
          consumeEvent()

          if (!event.repeat) {
            workspace.save()
          }

          return
        }

        if (action || blocked) {
          consumeEvent()
        }

        return
      }

      if (
        event.key === 'Escape' &&
        focusMode
      ) {
        consumeEvent()
        setFocusMode(false)
        return
      }

      if (action) {
        consumeEvent()

        if (!event.repeat) {
          executeAction(action)
        }

        return
      }

      if (blocked) {
        consumeEvent()
      }
    }

    window.addEventListener(
      'keydown',
      keyboardShortcuts,
      true,
    )

    return () => {
      window.removeEventListener(
        'keydown',
        keyboardShortcuts,
        true,
      )
    }
  })

  const menuFileId =
    tabMenu?.fileId ?? undefined

  return (
    <div
      className="research-studio"
      data-gramm="false"
      data-gramm_editor="false"
      data-enable-grammarly="false"
    >

      {/* Application titlebar */}

      <header className="rs-titlebar">
        <button
          type="button"
          className="rs-back-button"
          onClick={exitStudio}
          title="Return to research projects"
        >
          <ArrowLeft size={16} />
          <span>Projects</span>
        </button>

        <span className="rs-title-divider" />

        <span className="rs-title">
          Research Studio
        </span>

        <span className="rs-title-end">
          {project.name}
        </span>
      </header>

      {/* Workspace toolbar */}

      <div className="rs-toolbar">
        <div className="rs-toolbar-group">
          <FolderOpen size={17} />

          <span
            className="rs-project-name"
            title={project.name}
          >
            {project.name}
          </span>

          <span className="rs-toolbar-separator" />

          <span className="rs-environment">
            Python workspace
          </span>
        </div>

        <div className="rs-toolbar-group">
          <button
            type="button"
            className="rs-tool-button"
            onClick={() =>
              executeAction('commands')
            }
            title="Command palette (Alt+Shift+P)"
            aria-label="Open command palette"
          >
            <Command size={16} />
            Commands
          </button>

          <span className="rs-toolbar-separator" />

          <button
            type="button"
            className="rs-tool-button"
            onClick={() =>
              executeAction('save')
            }
            title="Save workspace (Ctrl+S)"
          >
            <Save size={15} />
            Save
          </button>

          <button
            type="button"
            className="rs-tool-button rs-run-button"
            disabled
            title="Python execution is not connected yet"
          >
            <Play size={15} />
            Run
          </button>

          <button
            type="button"
            className="rs-tool-button"
            disabled
            title="Backtesting engine is not connected yet"
          >
            <ChartLine size={16} />
            Backtest
          </button>

          <span className="rs-toolbar-separator" />

          <button
            type="button"
            className={`rs-tool-button ${
              focusMode ? 'rs-selected' : ''
            }`}
            onClick={() =>
              executeAction('focus')
            }
            title="Toggle focus mode (Alt+Shift+Z)"
            aria-pressed={focusMode}
          >
            {focusMode
              ? <Minimize2 size={16} />
              : <Maximize2 size={16} />}

            <span className="rs-focus-label">
              {focusMode
                ? 'Exit focus'
                : 'Focus'}
            </span>
          </button>

          <button
            type="button"
            className={`rs-icon-button ${
              showSidebar
                ? 'rs-selected'
                : ''
            }`}
            onClick={() =>
              executeAction('sidebar')
            }
            title="Toggle sidebar (Alt+B)"
            aria-label="Toggle sidebar"
            aria-pressed={showSidebar}
          >
            <PanelLeft size={18} />
          </button>

          <button
            type="button"
            className={`rs-icon-button ${
              showOutput
                ? 'rs-selected'
                : ''
            }`}
            onClick={() =>
              executeAction('output')
            }
            title="Toggle bottom panel (Alt+J)"
            aria-label="Toggle bottom panel"
            aria-pressed={showOutput}
          >
            <PanelBottom size={18} />
          </button>
        </div>
      </div>

      {/* Main workbench */}

      <main className="rs-workbench">

        {/* Far-left activity bar */}

        {!focusMode && (
          <nav
            className="rs-activity-bar"
            aria-label="Research tools"
          >
            <button
              type="button"
              className={`rs-activity-button ${
                activity === 'explorer' &&
                showSidebar
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                selectActivity('explorer')
              }
              title="Explorer"
              aria-label="Explorer"
              aria-pressed={
                activity === 'explorer' &&
                showSidebar
              }
            >
              <Files
                size={23}
                strokeWidth={1.5}
              />
            </button>

            <button
              type="button"
              className={`rs-activity-button ${
                activity === 'search' &&
                showSidebar
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                selectActivity('search')
              }
              title="Search workspace (Ctrl+Shift+F)"
              aria-label="Search workspace"
              aria-pressed={
                activity === 'search' &&
                showSidebar
              }
            >
              <Search
                size={23}
                strokeWidth={1.5}
              />
            </button>

            <button
              type="button"
              className={`rs-activity-button ${
                showOutput &&
                bottomPanel === 'terminal'
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                executeAction('terminal')
              }
              title="Terminal (Alt+T)"
              aria-label="Terminal"
              aria-pressed={
                showOutput &&
                bottomPanel === 'terminal'
              }
            >
              <SquareTerminal
                size={23}
                strokeWidth={1.5}
              />
            </button>
          </nav>
        )}

        {/* Explorer and workspace search */}

        {showSidebar && (
          <>
            <aside
              ref={explorerRef}
              className="rs-explorer"
              style={{
                width: sidebarWidth,
                flexBasis: sidebarWidth,
              }}
            >
              {activity === 'explorer' ? (
                <WorkspaceExplorer
                  projectName={project.name}
                  workspace={workspace}
                  activeFileId={activeFileId}
                  expanded={expanded}
                  setExpanded={setExpanded}
                  rootExpanded={rootExpanded}
                  setRootExpanded={setRootExpanded}
                  onOpen={openFile}
                  onDelete={deleteNode}
                />
              ) : (
                <>
                  <div className="rs-panel-heading">
                    Search
                  </div>

                  <div className="rs-search-panel">
                    <div className="rs-search-input">
                      <Search size={15} />

                      <input
                        ref={searchInputRef}
                        type="text"
                        autoFocus
                        value={searchQuery}
                        onChange={(event) =>
                          setSearchQuery(
                            event.currentTarget.value,
                          )
                        }
                        placeholder="Search in files"
                        aria-label="Search in files"
                        spellCheck={false}
                        autoComplete="off"
                        autoCorrect="off"
                        autoCapitalize="none"
                        data-gramm="false"
                        data-gramm_editor="false"
                        data-enable-grammarly="false"
                      />

                      {searchQuery && (
                        <button
                          type="button"
                          onClick={() => {
                            setSearchQuery('')
                            searchInputRef.current?.focus()
                          }}
                          aria-label="Clear search"
                        >
                          <X size={14} />
                        </button>
                      )}
                    </div>

                    <p className="rs-search-message">
                      {query
                        ? `${searchResults.length} ${
                            searchResults.length === 1
                              ? 'matching file'
                              : 'matching files'
                          }`
                        : 'Search filenames and source code.'}
                    </p>

                    {searchResults.map((result) => (
                      <div
                        key={result.file.id}
                        className="rs-search-result"
                      >
                        <button
                          type="button"
                          className="rs-search-file"
                          title={result.path}
                          onClick={() =>
                            openFile(result.file.id)
                          }
                        >
                          <WorkspaceFileIcon
                            name={result.file.name}
                          />

                          <span>{result.path}</span>

                          <span className="rs-search-count">
                            {result.lines.length}
                          </span>
                        </button>

                        {result.lines.map((line) => (
                          <button
                            type="button"
                            className="rs-search-line"
                            key={line.number}
                            title={
                              `${result.path}:${line.number}:${line.column}`
                            }
                            onClick={() =>
                              navigateTo(
                                result.file.id,
                                line.number,
                                line.column,
                              )
                            }
                          >
                            <span className="rs-line-number">
                              {line.number}
                            </span>

                            <span className="rs-line-text">
                              {line.text.trim()}
                            </span>
                          </button>
                        ))}
                      </div>
                    ))}
                  </div>
                </>
              )}
            </aside>

            <ResizeHandle
              axis="horizontal"
              label="Resize research sidebar"
              value={sidebarWidth}
              min={170}
              max={480}
              onResize={setSidebarWidth}
            />
          </>
        )}

        {/* Editor work area */}

        <section className="rs-editor-area">

          {/* Pinned and draggable editor tabs */}

          <div
            className="rs-tabs"
            onContextMenu={(event) => {
              event.preventDefault()
              event.stopPropagation()

              const target = event.target

              const tab =
                target instanceof Element
                  ? target.closest<HTMLElement>(
                      '[data-file-id]',
                    )
                  : null

              setPaletteMode(null)
              setGoToLineOpen(false)

              setTabMenu({
                x: event.clientX,
                y: event.clientY,
                fileId:
                  tab?.dataset.fileId ?? null,
              })
            }}
          >
            {visibleTabs.map((id) => {
              const file = files.find(
                (item) => item.id === id,
              )

              if (!file) return null

              const isPinned =
                pinnedIds.has(id)

              const isDragging =
                draggedTabId === id

              const isDropTarget =
                dropTarget?.id === id

              return (
                <div
                  key={id}
                  data-file-id={id}
                  draggable
                  className={[
                    'rs-tab',

                    id === activeFileId
                      ? 'rs-tab-active'
                      : '',

                    isPinned
                      ? 'rs-tab-pinned'
                      : '',

                    isDragging
                      ? 'rs-tab-dragging'
                      : '',

                    isDropTarget
                      ? `rs-tab-drop-${dropTarget.side}`
                      : '',
                  ].join(' ')}
                  onDragStart={(event) => {
                    setDraggedTabId(id)
                    setDropTarget(null)
                    setTabMenu(null)

                    event.dataTransfer.effectAllowed =
                      'move'

                    event.dataTransfer.setData(
                      'application/x-quantdesk-tab',
                      id,
                    )
                  }}
                  onDragOver={(event) => {
                    if (!draggedTabId) return

                    event.preventDefault()

                    if (
                      !canDropOn(
                        draggedTabId,
                        id,
                      )
                    ) {
                      event.dataTransfer.dropEffect =
                        'none'

                      setDropTarget(null)
                      return
                    }

                    event.dataTransfer.dropEffect =
                      'move'

                    const bounds =
                      event.currentTarget
                        .getBoundingClientRect()

                    const side: DropSide =
                      event.clientX <
                        bounds.left +
                          bounds.width / 2
                        ? 'before'
                        : 'after'

                    setDropTarget((previous) =>
                      previous?.id === id &&
                      previous.side === side
                        ? previous
                        : { id, side },
                    )
                  }}
                  onDragLeave={(event) => {
                    const related =
                      event.relatedTarget

                    if (
                      related instanceof Node &&
                      event.currentTarget
                        .contains(related)
                    ) {
                      return
                    }

                    setDropTarget((previous) =>
                      previous?.id === id
                        ? null
                        : previous,
                    )
                  }}
                  onDrop={(event) => {
                    event.preventDefault()

                    if (
                      draggedTabId &&
                      canDropOn(
                        draggedTabId,
                        id,
                      )
                    ) {
                      const bounds =
                        event.currentTarget
                          .getBoundingClientRect()

                      const side: DropSide =
                        event.clientX <
                          bounds.left +
                            bounds.width / 2
                          ? 'before'
                          : 'after'

                      setOpenTabs(
                        moveEditorTab(
                          visibleTabs,
                          tabState.pinnedIds,
                          draggedTabId,
                          id,
                          side,
                        ),
                      )
                    }

                    clearTabDrag()
                  }}
                  onDragEnd={clearTabDrag}
                  onMouseDown={(event) => {
                    if (event.button === 1) {
                      event.preventDefault()
                    }
                  }}
                  onAuxClick={(event) => {
                    if (event.button === 1) {
                      event.preventDefault()
                      closeTab(id)
                    }
                  }}
                >
                  <button
                    type="button"
                    className="rs-tab-name"
                    title={getNodePath(
                      workspace.nodes,
                      id,
                    )}
                    aria-label={`Open ${file.name}`}
                    onClick={() => openFile(id)}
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

                    {isPinned && (
                      <Pin
                        size={12}
                        className="rs-tab-pin-icon"
                        aria-label="Pinned tab"
                      />
                    )}

                    {workspace.dirtyIds.has(id) && (
                      <span
                        className="rs-tab-dirty"
                        title="Unsaved changes"
                      />
                    )}
                  </button>

                  <button
                    type="button"
                    className="rs-tab-close"
                    onClick={() => closeTab(id)}
                    title={`Close ${file.name}`}
                    aria-label={`Close ${file.name}`}
                  >
                    <X size={14} />
                  </button>
                </div>
              )
            })}
          </div>

          {/* File breadcrumb */}

          {currentFile && (
            <div className="rs-breadcrumb">
              <span translate="no">
                {project.name}
              </span>

              <span>/</span>

              <WorkspaceFileIcon
                name={currentFile.name}
              />

              <span translate="no">
                {getNodePath(
                  workspace.nodes,
                  currentFile.id,
                )}
              </span>
            </div>
          )}

          {/* Monaco editor */}

          <div
            className="rs-editor"
            translate="no"
            data-gramm="false"
            data-gramm_editor="false"
            data-enable-grammarly="false"
          >
            {currentFile ? (
              <SessionPythonEditor
                key={currentFile.id}
                ownerId={ownerId}
                projectId={project.id}
                fileId={currentFile.id}
                filename={currentFile.name}
                value={currentFile.content}
                navigation={navigation}
                onNavigationHandled={
                  handleNavigationHandled
                }
                onCursorChange={setCursor}
                onChange={(content) =>
                  workspace.updateFile(
                    currentFile.id,
                    content,
                  )
                }
              />
            ) : (
              <div className="rs-empty-editor">
                <FileCode2
                  size={42}
                  strokeWidth={1}
                />

                <p>No file is open.</p>

                <button
                  type="button"
                  className="rs-tool-button"
                  onClick={() => {
                    setFocusMode(false)
                    setActivity('explorer')
                    setSidebarVisible(true)
                  }}
                >
                  <FolderOpen size={16} />
                  Open explorer
                </button>

                <button
                  type="button"
                  className="rs-tool-button"
                  onClick={() =>
                    executeAction('quick-open')
                  }
                  title="Quick open file (Alt+P)"
                >
                  <Search size={16} />
                  Quick open file
                </button>

                {reopenCandidate && (
                  <button
                    type="button"
                    className="rs-tool-button"
                    onClick={reopenClosedTab}
                  >
                    Reopen closed tab
                  </button>
                )}
              </div>
            )}
          </div>

          {/* Resizable output and terminal panel */}

          {showOutput && (
            <>
              <ResizeHandle
                axis="vertical"
                label="Resize bottom panel"
                value={outputHeight}
                min={100}
                max={440}
                onResize={setOutputHeight}
              />

              <section
                className="rs-output"
                style={{
                  height: outputHeight,
                }}
                aria-label={
                  bottomPanel === 'terminal'
                    ? 'Terminal'
                    : 'Output'
                }
              >
                <div className="rs-output-header">
                  <div className="rs-bottom-tabs">
                    <button
                      type="button"
                      className={
                        bottomPanel === 'output'
                          ? 'rs-bottom-tab-active'
                          : ''
                      }
                      onClick={() =>
                        setBottomPanel('output')
                      }
                      aria-pressed={
                        bottomPanel === 'output'
                      }
                    >
                      Output
                    </button>

                    <button
                      type="button"
                      className={
                        bottomPanel === 'terminal'
                          ? 'rs-bottom-tab-active'
                          : ''
                      }
                      onClick={() =>
                        setBottomPanel('terminal')
                      }
                      aria-pressed={
                        bottomPanel === 'terminal'
                      }
                    >
                      Terminal
                    </button>
                  </div>

                  <button
                    type="button"
                    className="rs-icon-button"
                    onClick={() =>
                      setOutputVisible(false)
                    }
                    aria-label="Close bottom panel"
                    title="Close bottom panel"
                  >
                    <X size={16} />
                  </button>
                </div>

                <div className="rs-output-content">
                  {bottomPanel === 'output' ? (
                    <>
                      <div>
                        Research workspace initialized.
                      </div>

                      <div className="rs-output-muted">
                        Project: {project.name}
                      </div>

                      <div className="rs-output-muted">
                        Python execution environment not connected.
                      </div>

                      {workspace.saveError && (
                        <div className="rs-save-error">
                          {workspace.saveError}
                        </div>
                      )}
                    </>
                  ) : (
                    <div
                      className="rs-terminal-content"
                      translate="no"
                    >
                      <div>
                        QuantDesk Python environment
                      </div>

                      <div className="rs-output-muted">
                        Project: {project.name}
                      </div>

                      <div className="rs-output-muted">
                        Execution runtime not connected.
                      </div>

                      <div className="rs-output-muted">
                        Terminal sessions will be available
                        with the Strategy Runner.
                      </div>
                    </div>
                  )}
                </div>
              </section>
            </>
          )}
        </section>
      </main>

      {/* Live editor statusbar */}

      <footer className="rs-statusbar">
        <div className="rs-status-group">
          <span className="rs-status-dot" />

          <span>
            {files.length}{' '}
            {files.length === 1
              ? 'file'
              : 'files'}
          </span>

          <span
            className={`rs-save-status ${
              workspace.saveError
                ? 'rs-save-error'
                : ''
            }`}
            title={workspace.status}
            role="status"
          >
            {workspace.status}
          </span>

          {(
            sessionSaveFailed ||
            tabStateSaveFailed
          ) && (
            <span
              className="rs-save-error"
              role="status"
            >
              Session not saved
            </span>
          )}

          {focusMode && (
            <span className="rs-focus-status">
              Focus mode · Esc to exit
            </span>
          )}
        </div>

        <div className="rs-status-group">

          {currentFile && (
            <button
              type="button"
              className="rs-cursor-position"
              title="Go to Line (Alt+G)"
              onClick={() =>
                executeAction('go-to-line')
              }
            >
              {displayedCursor
                ? `Ln ${displayedCursor.lineNumber}, Col ${displayedCursor.column}`
                : 'Ln —, Col —'}
            </button>
          )}

          <span>Spaces: 4</span>

          <span>UTF-8</span>

          <span>
            {currentFile?.name
              .toLowerCase().endsWith('.py')
              ? 'Python'
              : currentFile?.name
                  .toLowerCase().endsWith('.md')
                ? 'Markdown'
                : 'Text'}
          </span>
        </div>
      </footer>

      {/* Editor tab context menu */}

      {tabMenu &&
        !paletteMode &&
        !goToLineOpen && (
          <EditorTabMenu
            key={
              `${tabMenu.x}:${tabMenu.y}:${tabMenu.fileId}`
            }
            position={tabMenu}
            isPinned={
              menuFileId
                ? pinnedIds.has(menuFileId)
                : false
            }
            canReopen={
              Boolean(reopenCandidate)
            }
            canCloseOthers={
              getClosableTabs(
                visibleTabs,
                tabState.pinnedIds,
                'others',
                menuFileId,
              ).length > 0
            }
            canCloseRight={
              getClosableTabs(
                visibleTabs,
                tabState.pinnedIds,
                'right',
                menuFileId,
              ).length > 0
            }
            canCloseAll={
              getClosableTabs(
                visibleTabs,
                tabState.pinnedIds,
                'all',
              ).length > 0
            }
            onCreate={createFileFromTabMenu}
            onTogglePin={() => {
              if (menuFileId) {
                togglePin(menuFileId)
              }
            }}
            onReveal={() => {
              if (menuFileId) {
                revealFile(menuFileId)
              }
            }}
            onReopen={reopenClosedTab}
            onClose={() => {
              if (menuFileId) {
                closeTab(menuFileId)
              }
            }}
            onCloseOthers={() => {
              if (menuFileId) {
                closeOtherTabs(menuFileId)
              }
            }}
            onCloseRight={() => {
              if (menuFileId) {
                closeTabsToRight(menuFileId)
              }
            }}
            onCloseAll={closeAllTabs}
            onSave={() => {
              workspace.save()
            }}
            onDismiss={() =>
              setTabMenu(null)
            }
          />
        )}

      {/* Command palette and quick open */}

      {paletteMode && (
        <CommandPalette
          key={paletteMode}
          mode={paletteMode}
          items={
            paletteMode === 'commands'
              ? availableCommands
              : quickOpenFiles
          }
          onPick={pickPaletteItem}
          onDismiss={() =>
            setPaletteMode(null)
          }
        />
      )}

      {/* Go to Line */}

      {goToLineOpen &&
        currentFile && (
          <GoToLineDialog
            key={currentFile.id}
            filename={currentFile.name}
            lineCount={lineCount}
            currentLine={
              displayedCursor?.lineNumber ?? 1
            }
            onNavigate={submitGoToLine}
            onDismiss={() =>
              setGoToLineOpen(false)
            }
          />
        )}

    </div>
  )
}

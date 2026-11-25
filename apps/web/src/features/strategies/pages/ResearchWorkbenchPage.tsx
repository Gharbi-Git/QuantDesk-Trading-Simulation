import { useEffect, useRef, useState } from 'react'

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
  Play,
  Save,
  Search,
  SquareTerminal,
  X,
} from 'lucide-react'

import {
  CommandPalette,
} from '../components/commands/CommandPalette'

import {
  EditorTabMenu,
} from '../components/workbench/EditorTabMenu'

import type {
  TabMenuPosition,
} from '../components/workbench/EditorTabMenu'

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
  SessionPythonEditor,
} from '../components/editor/SessionPythonEditor'

import {
  useWorkbenchSession,
} from '../hooks/useWorkbenchSession'

import {
  WorkspaceExplorer,
  WorkspaceFileIcon,
} from '../components/explorer/WorkspaceExplorer'

import {
  ResizeHandle,
} from '../components/workbench/ResizeHandle'

import {
  useResearchWorkspace,
} from '../hooks/useResearchWorkspace'

import {
  getNodePath,
  isFile,
} from '../types/workspace'

import type {
  ResearchProject,
} from '../types/projects'

import './research-studio.css'

type Activity = 'explorer' | 'search'

type BottomPanel = 'output' | 'terminal'

type ResearchWorkbenchProps = {
  ownerId: string
  project: ResearchProject
  onExit: () => void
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

  const searchInputRef =
    useRef<HTMLInputElement>(null)

  const currentFile = files.find(
    (file) => file.id === activeFileId,
  )

  const showSidebar =
    sidebarVisible && !focusMode

  const showOutput =
    outputVisible && !focusMode

  const availableCommands =
    workbenchCommands.filter((command) => {
      if (command.id === 'close-tab') {
        return Boolean(activeFileId)
      }

      if (
        command.id === 'next-tab' ||
        command.id === 'previous-tab'
      ) {
        return openTabs.length > 1
      }

      return true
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
            .split('\n')
            .map((text, index) => ({
              text,
              number: index + 1,
            }))
            .filter((line) =>
              line.text.toLowerCase().includes(query),
            )

          return {
            file,
            path,
            lines,
          }
        })
        .filter(
          (result) =>
            result.path.toLowerCase().includes(query) ||
            result.lines.length > 0,
        )
    : []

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

  function openFile(id: string) {
    setOpenTabs((previous) =>
      previous.includes(id)
        ? previous
        : [...previous, id],
    )

    setActiveFileId(id)
  }

  function closeTab(id: string) {
    const index = openTabs.indexOf(id)

    if (index === -1) return

    const remaining = openTabs.filter(
      (tab) => tab !== id,
    )

    setOpenTabs(remaining)

    if (activeFileId === id) {
      const nextIndex = Math.min(
        index,
        remaining.length - 1,
      )

      setActiveFileId(
        remaining[nextIndex] ?? null,
      )
    }
  }

  function closeOtherTabs(id: string) {
    if (!openTabs.includes(id)) return

    setOpenTabs([id])
    setActiveFileId(id)
  }

  function closeAllTabs() {
    setOpenTabs([])
    setActiveFileId(null)
  }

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
      (file) => file.id === tabMenu?.fileId,
    )

    const parentId =
      target?.parentId ?? null

    const id = workspace.create(
      'file',
      parentId,
      name,
    )

    setRootExpanded(true)

    if (parentId) {
      const ancestors = new Set<string>()

      let currentParentId:
        string | null = parentId

      while (
        currentParentId &&
        !ancestors.has(currentParentId)
      ) {
        ancestors.add(currentParentId)

        const parent =
          workspace.nodes.find(
            (node) =>
              node.id === currentParentId,
          )

        currentParentId =
          parent?.parentId ?? null
      }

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

  function deleteNode(id: string) {
    const removed =
      workspace.remove(id)

    const remaining = openTabs.filter(
      (tab) => !removed.has(tab),
    )

    setOpenTabs(remaining)

    setExpanded((previous) =>
      new Set(
        [...previous].filter(
          (folderId) =>
            !removed.has(folderId),
        ),
      ),
    )

    if (
      activeFileId &&
      removed.has(activeFileId)
    ) {
      setActiveFileId(
        remaining.at(-1) ?? null,
      )
    }

    setTabMenu(null)
  }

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

    onExit()
  }

  function executeAction(
    action: WorkbenchAction,
  ) {
    switch (action) {
      case 'commands':
        setTabMenu(null)
        setPaletteMode('commands')
        break

      case 'quick-open':
        setTabMenu(null)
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
          openTabs,
          activeFileId,
          action === 'next-tab'
            ? 'next'
            : 'previous',
        )

        if (
          nextId &&
          files.some(
            (file) => file.id === nextId,
          )
        ) {
          openFile(nextId)
        }

        break
      }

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

      if (paletteMode || tabMenu) {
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

  return (
    <div
      className="research-studio"
      data-gramm="false"
      data-gramm_editor="false"
      data-enable-grammarly="false"
    >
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
              focusMode
                ? 'rs-selected'
                : ''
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
              showOutput &&
              bottomPanel === 'output'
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

      <main className="rs-workbench">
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

        {showSidebar && (
          <>
            <aside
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
                            title={`Open ${result.path}`}
                            onClick={() =>
                              openFile(result.file.id)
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

        <section className="rs-editor-area">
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

              setTabMenu({
                x: event.clientX,
                y: event.clientY,
                fileId:
                  tab?.dataset.fileId ?? null,
              })
            }}
          >
            {[...new Set(openTabs)].map((id) => {
              const file = files.find(
                (item) => item.id === id,
              )

              if (!file) return null

              return (
                <div
                  key={id}
                  data-file-id={id}
                  className={`rs-tab ${
                    id === activeFileId
                      ? 'rs-tab-active'
                      : ''
                  }`}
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

          <div
            className="rs-editor"
            data-gramm="false"
            data-gramm_editor="false"
            data-enable-grammarly="false"
            translate="no"
          >
            {currentFile ? (
              <SessionPythonEditor
                key={currentFile.id}
                ownerId={ownerId}
                projectId={project.id}
                fileId={currentFile.id}
                filename={currentFile.name}
                value={currentFile.content}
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
              </div>
            )}
          </div>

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

          {sessionSaveFailed && (
            <span
              className="rs-save-error"
              role="status"
              title="The workspace layout could not be saved."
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
          <span>Spaces: 4</span>
          <span>UTF-8</span>
          <span>
            {currentFile?.name.toLowerCase().endsWith('.py')
              ? 'Python'
              : currentFile?.name.toLowerCase().endsWith('.md')
                ? 'Markdown'
                : 'Text'}
          </span>
        </div>
      </footer>

      {tabMenu && !paletteMode && (
        <EditorTabMenu
          key={`${tabMenu.x}:${tabMenu.y}:${tabMenu.fileId}`}
          position={tabMenu}
          hasTabs={openTabs.length > 0}
          onCreate={createFileFromTabMenu}
          onClose={() => {
            if (tabMenu.fileId) {
              closeTab(tabMenu.fileId)
            }
          }}
          onCloseOthers={() => {
            if (tabMenu.fileId) {
              closeOtherTabs(tabMenu.fileId)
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
    </div>
  )
}

import { useEffect, useState } from 'react'

import {
  ArrowLeft,
  ChartLine,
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
  X,
} from 'lucide-react'

import { PythonEditor } from '../components/editor/PythonEditor'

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

import type { ResearchProject } from '../types/projects'

import './research-studio.css'

type Activity = 'explorer' | 'search'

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

  const [openTabs, setOpenTabs] = useState<string[]>(
    () => files[0] ? [files[0].id] : [],
  )

  const [activeFileId, setActiveFileId] =
    useState<string | null>(
      () => files[0]?.id ?? null,
    )

  const [activity, setActivity] =
    useState<Activity>('explorer')

  const [sidebarVisible, setSidebarVisible] =
    useState(true)

  const [outputVisible, setOutputVisible] =
    useState(true)

  const [sidebarWidth, setSidebarWidth] =
    useState(240)

  const [outputHeight, setOutputHeight] =
    useState(190)

  const [focusMode, setFocusMode] =
    useState(false)

  const [searchQuery, setSearchQuery] =
    useState('')

  const currentFile = files.find(
    (file) => file.id === activeFileId,
  )

  const showSidebar =
    sidebarVisible && !focusMode

  const showOutput =
    outputVisible && !focusMode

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

  const saveWorkspace = workspace.save

  useEffect(() => {
    function keyboardShortcuts(event: KeyboardEvent) {
      if (
        (event.ctrlKey || event.metaKey) &&
        event.key.toLowerCase() === 's'
      ) {
        event.preventDefault()
        event.stopPropagation()

        saveWorkspace()
      }

      if (
        event.key === 'Escape' &&
        focusMode
      ) {
        setFocusMode(false)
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
  }, [saveWorkspace, focusMode])

  function selectActivity(next: Activity) {
    setFocusMode(false)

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
    const remaining = openTabs.filter(
      (tab) => tab !== id,
    )

    setOpenTabs(remaining)

    if (activeFileId === id) {
      setActiveFileId(
        remaining.at(-1) ?? null,
      )
    }
  }

  function deleteNode(id: string) {
    const removed = workspace.remove(id)

    const remaining = openTabs.filter(
      (tab) => !removed.has(tab),
    )

    setOpenTabs(remaining)

    if (
      activeFileId &&
      removed.has(activeFileId)
    ) {
      setActiveFileId(
        remaining.at(-1) ?? null,
      )
    }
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

    onExit()
  }

  return (
    <div className="research-studio">

      {/* Application titlebar */}

      <header className="rs-titlebar">
        <button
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
            className="rs-tool-button"
            onClick={() => workspace.save()}
            title="Save workspace (Ctrl+S)"
          >
            <Save size={15} />
            Save
          </button>

          <button
            className="rs-tool-button rs-run-button"
            disabled
            title="Python execution is not connected yet"
          >
            <Play size={15} />
            Run
          </button>

          <button
            className="rs-tool-button"
            disabled
            title="Backtesting engine is not connected yet"
          >
            <ChartLine size={16} />
            Backtest
          </button>

          <span className="rs-toolbar-separator" />

          <button
            className={`rs-tool-button ${
              focusMode ? 'rs-selected' : ''
            }`}
            onClick={() =>
              setFocusMode(!focusMode)
            }
            title="Toggle focus mode"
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
            className={`rs-icon-button ${
              showSidebar ? 'rs-selected' : ''
            }`}
            onClick={() => {
              setFocusMode(false)
              setSidebarVisible(!showSidebar)
            }}
            title="Toggle sidebar"
            aria-label="Toggle sidebar"
            aria-pressed={showSidebar}
          >
            <PanelLeft size={18} />
          </button>

          <button
            className={`rs-icon-button ${
              showOutput ? 'rs-selected' : ''
            }`}
            onClick={() => {
              setFocusMode(false)
              setOutputVisible(!showOutput)
            }}
            title="Toggle output"
            aria-label="Toggle output"
            aria-pressed={showOutput}
          >
            <PanelBottom size={18} />
          </button>

        </div>
      </div>

      {/* Main workbench */}

      <main className="rs-workbench">

        {/* Activity bar */}

        {!focusMode && (
          <nav
            className="rs-activity-bar"
            aria-label="Research tools"
          >
            <button
              className={`rs-activity-button ${
                activity === 'explorer' && showSidebar
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                selectActivity('explorer')
              }
              title="Explorer"
              aria-label="Explorer"
              aria-pressed={
                activity === 'explorer' && showSidebar
              }
            >
              <Files
                size={23}
                strokeWidth={1.5}
              />
            </button>

            <button
              className={`rs-activity-button ${
                activity === 'search' && showSidebar
                  ? 'rs-activity-active'
                  : ''
              }`}
              onClick={() =>
                selectActivity('search')
              }
              title="Search workspace"
              aria-label="Search workspace"
              aria-pressed={
                activity === 'search' && showSidebar
              }
            >
              <Search
                size={23}
                strokeWidth={1.5}
              />
            </button>

          </nav>
        )}

        {/* Explorer and search sidebar */}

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
                        autoFocus
                        value={searchQuery}
                        onChange={(event) =>
                          setSearchQuery(
                            event.target.value,
                          )
                        }
                        placeholder="Search in files"
                        aria-label="Search in files"
                      />

                      {searchQuery && (
                        <button
                          onClick={() =>
                            setSearchQuery('')
                          }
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
                          className="rs-search-file"
                          title={result.path}
                          onClick={() =>
                            openFile(result.file.id)
                          }
                        >
                          <WorkspaceFileIcon
                            name={result.file.name}
                          />

                          <span>
                            {result.path}
                          </span>

                          <span className="rs-search-count">
                            {result.lines.length}
                          </span>
                        </button>

                        {result.lines.map((line) => (
                          <button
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

        {/* Editor work area */}

        <section className="rs-editor-area">

          {/* Open file tabs */}

          <div className="rs-tabs">
            {openTabs.map((id) => {
              const file = files.find(
                (item) => item.id === id,
              )

              if (!file) return null

              return (
                <div
                  key={id}
                  className={`rs-tab ${
                    id === activeFileId
                      ? 'rs-tab-active'
                      : ''
                  }`}
                >
                  <button
                    className="rs-tab-name"
                    title={getNodePath(
                      workspace.nodes,
                      id,
                    )}
                    onClick={() => openFile(id)}
                  >
                    <WorkspaceFileIcon
                      name={file.name}
                    />

                    <span>{file.name}</span>

                    {workspace.dirtyIds.has(id) && (
                      <span
                        className="rs-tab-dirty"
                        title="Unsaved changes"
                      />
                    )}
                  </button>

                  <button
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
              <span>{project.name}</span>
              <span>/</span>

              <WorkspaceFileIcon
                name={currentFile.name}
              />

              <span>
                {getNodePath(
                  workspace.nodes,
                  currentFile.id,
                )}
              </span>
            </div>
          )}

          {/* Monaco code editor */}

          <div className="rs-editor">
            {currentFile ? (
              <PythonEditor
                fileId={`${ownerId}/${project.id}/${currentFile.id}`}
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

              </div>
            )}
          </div>

          {/* Resizable output panel */}

          {showOutput && (
            <>
              <ResizeHandle
                axis="vertical"
                label="Resize output panel"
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
              >
                <div className="rs-output-header">
                  <span className="rs-output-label">
                    Output
                  </span>

                  <button
                    className="rs-icon-button"
                    onClick={() =>
                      setOutputVisible(false)
                    }
                    aria-label="Close output panel"
                    title="Close output panel"
                  >
                    <X size={16} />
                  </button>
                </div>

                <div className="rs-output-content">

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

                </div>
              </section>
            </>
          )}

        </section>

      </main>

      {/* Application statusbar */}

      <footer className="rs-statusbar">

        <div className="rs-status-group">

          <span className="rs-status-dot" />

          <span>
            {files.length}{' '}
            {files.length === 1 ? 'file' : 'files'}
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

    </div>
  )
}

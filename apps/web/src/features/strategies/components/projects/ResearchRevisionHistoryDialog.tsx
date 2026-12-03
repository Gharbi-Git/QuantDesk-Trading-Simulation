import {
  useContext,
  useEffect,
  useId,
  useMemo,
  useRef,
  useState,
} from 'react'

import {
  ArrowLeft,
  FileCode2,
  FileText,
  Folder,
  GitCommitHorizontal,
  History,
  Lock,
  RefreshCw,
  GitCompare,
} from 'lucide-react'

import {
  useResearchRevisionHistory,
} from '../../hooks/useResearchRevisionHistory'

import type {
  HistoricalSnapshot,
} from '../../hooks/useResearchRevisionHistory'

import {
  isCurrentResearchRevision,
} from '../../api/researchRevisionCatalog'

import {
  getNodePath,
  resolveEditorLanguage,
} from '../../types/workspace'

import {
  ResearchThemeContext,
} from '../settings/ResearchThemeContext'
import {
  ResearchRevisionRestoreControls,
} from './ResearchRevisionRestoreControls'

import type {
  ResearchRevisionRestoration,
} from './ResearchRevisionRestoreControls'

import type {
  ProjectExecutionSettings,
} from '../../types/runConfigurations'

import {
  ThemedMonacoEditor,
} from '../settings/ThemedMonacoEditor'

import './research-revision-history.css'
import {
  ResearchRevisionComparisonPanel,
} from './ResearchRevisionComparisonPanel'

// ============================================================
// 1. Component contracts
// ============================================================

type Props = {
  projectId: string

  projectName: string

  restoration?: ResearchRevisionRestoration

  restorationBusy?: boolean

  runSettings: ProjectExecutionSettings
  runConfigurationsVerified?: boolean

  onCancel: () => void
}
type SnapshotViewerProps = {
  snapshot: HistoricalSnapshot
}

// ============================================================
// 2. Presentation helpers
// ============================================================

function formatDate(
  timestamp: string,
): string {
  return new Intl.DateTimeFormat(
    undefined,
    {
      dateStyle: 'medium',

      timeStyle: 'medium',
    },
  ).format(new Date(timestamp))
}

function formatBytes(
  bytes: number,
): string {
  if (bytes < 1024) {
    return `${bytes} B`
  }

  if (bytes < 1024 * 1024) {
    return `${(bytes / 1024).toFixed(1)} KB`
  }

  return (
    `${(bytes / (1024 * 1024)).toFixed(2)} MB`
  )
}

// ============================================================
// 3. Isolated historical workspace viewer
// ============================================================

function HistoricalSnapshotViewer({
  snapshot,
}: SnapshotViewerProps) {
  const revision =
    snapshot.revision

  const instanceId =
    useId()

  const nodes = useMemo(
    () =>
      snapshot.nodes
        .map((node) => ({
          node,

          path: getNodePath(
            snapshot.nodes,
            node.id,
          ),
        }))
        .sort((first, second) =>
          first.path.localeCompare(
            second.path,
          ),
        ),

    [snapshot],
  )

  const [selectedFileId, setSelectedFileId] =
    useState<string | null>(() => {
      return (
        nodes.find(
          (item) =>
            item.node.kind === 'file',
        )?.node.id
        ?? null
      )
    })

  const selected =
    nodes.find(
      (item) =>
        item.node.id === selectedFileId,
    )

  const selectedFile =
    selected?.node.kind === 'file'
      ? selected.node
      : null

  // Historical Monaco models have their own
  // URI namespace, separate from active models.

  const modelPath =
    selectedFile
      ? (
          'inmemory://quantdesk-history/'
          + encodeURIComponent(instanceId)
          + '/'
          + encodeURIComponent(
              revision.projectId,
            )
          + '/'
          + encodeURIComponent(revision.id)
          + '/'
          + encodeURIComponent(selectedFile.id)
          + '/'
          + encodeURIComponent(selectedFile.name)
        )
      : ''

  return (
    <div className="rh-snapshot">
      {/* ======================================================
          Revision metadata
          ====================================================== */}

      <header className="rh-snapshot-header">
        <div>
          <h2>
            Revision #{revision.revisionNumber}
          </h2>

          <p>
            {formatDate(revision.createdAtUtc)}
          </p>
        </div>

        <span className="rh-readonly">
          <Lock size={14} />

          Read-only
        </span>
      </header>

      <div className="rh-metadata">
        <span>
          {snapshot.nodes.length}{' '}
          workspace items
        </span>

        <span>
          Compressed: {
            formatBytes(
              revision.compressedSizeBytes,
            )
          }
        </span>

        <span>
          Expanded: {
            formatBytes(
              revision.uncompressedSizeBytes,
            )
          }
        </span>

        <span>
          Format {revision.formatVersion}
        </span>
      </div>

      {/* ======================================================
          Historical workspace explorer
          ====================================================== */}

      <div className="rh-source-layout">
        <aside
          className="rh-explorer"
          aria-label="Historical workspace explorer"
        >
          <div className="rh-pane-heading">
            <Folder size={15} />

            Historical files
          </div>

          {nodes.length === 0 ? (
            <p className="rh-muted-message">
              This revision contains an empty workspace.
            </p>
          ) : (
            <div className="rh-file-list">
              {nodes.map(({ node, path }) => {
                const depth =
                  path.split('/').length - 1

                const indentation =
                  `${12 + depth * 16}px`

                if (node.kind === 'folder') {
                  return (
                    <div
                      key={node.id}
                      className="rh-folder-row"
                      style={{
                        paddingInlineStart:
                          indentation,
                      }}
                      title={path}
                    >
                      <Folder
                        size={15}
                        className="rh-folder-icon"
                      />

                      <span>
                        {node.name}
                      </span>
                    </div>
                  )
                }

                return (
                  <button
                    key={node.id}
                    type="button"
                    className={
                      node.id === selectedFileId
                        ? 'rh-file-row rh-selected'
                        : 'rh-file-row'
                    }
                    style={{
                      paddingInlineStart:
                        indentation,
                    }}
                    title={path}
                    aria-pressed={
                      node.id === selectedFileId
                    }
                    onClick={() => {
                      setSelectedFileId(
                        node.id,
                      )
                    }}
                  >
                    {node.name.toLowerCase().endsWith('.py') ? (
                      <FileCode2
                        size={15}
                        className="rh-python-icon"
                      />
                    ) : (
                      <FileText size={15} />
                    )}

                    <span>
                      {node.name}
                    </span>
                  </button>
                )
              })}
            </div>
          )}
        </aside>

        {/* ====================================================
            Historical Monaco editor
            ==================================================== */}

        <section className="rh-editor-pane">
          <div className="rh-pane-heading">
            <FileCode2 size={15} />

            <span className="rh-file-path">
              {selected?.path
                ?? 'Historical source'}
            </span>

            <Lock size={13} />
          </div>

          <div className="rh-editor-container">
            {selectedFile ? (
              <ThemedMonacoEditor
                key={modelPath}

                height="100%"

                width="100%"

                path={modelPath}

                value={selectedFile.content}

                language={
                  resolveEditorLanguage(
                    selectedFile.name,
                  )
                }

                theme="quantdesk-research"

                saveViewState={false}

                keepCurrentModel={false}

                beforeMount={(monaco) => {
                  monaco.editor.defineTheme(
                    'quantdesk-research',
                    {
                      base: 'vs-dark',

                      inherit: true,

                      rules: [],

                      colors: {
                        'editor.background':
                          '#191b1e',

                        'editor.foreground':
                          '#d4d7dd',

                        'editorLineNumber.foreground':
                          '#626872',

                        'editorLineNumber.activeForeground':
                          '#c8cdd5',

                        'editorCursor.foreground':
                          '#a6c4e8',

                        'editor.lineHighlightBackground':
                          '#ffffff07',

                        'editor.selectionBackground':
                          '#365778',

                        'editorIndentGuide.background1':
                          '#30343a',

                        'editorIndentGuide.activeBackground1':
                          '#505862',

                        'editorWidget.background':
                          '#24272b',

                        'editorWidget.border':
                          '#3b4149',
                      },
                    },
                  )
                }}

                options={{
                  readOnly: true,

                  domReadOnly: true,

                  automaticLayout: true,

                  scrollBeyondLastLine: false,

                  editContext: false,

                  renderLineHighlight: 'none',

                  accessibilitySupport: 'auto',

                  padding: {
                    top: 12,

                    bottom: 12,
                  },
                }}
              />
            ) : (
              <div className="rh-placeholder">
                <FileText size={32} />

                <p>
                  Select a historical file to inspect
                  its saved source.
                </p>
              </div>
            )}
          </div>
        </section>
      </div>

      {/* ======================================================
          Archive information
          ====================================================== */}

      <footer className="rh-snapshot-footer">
        <span>
          <Lock size={13} />

          Immutable PostgreSQL revision
        </span>

        <code
          title={revision.archiveDigest}
        >
          {revision.archiveDigest}
        </code>
      </footer>
    </div>
  )
}

// ============================================================
// 4. Historical revision dialog
// ============================================================

export function ResearchRevisionHistoryDialog({
  projectId,
  projectName,
  restoration,
  restorationBusy = false,
  runSettings,
  runConfigurationsVerified = false,

  onCancel,
}: Props) {
  const preferences =
    useContext(ResearchThemeContext)

  const history =
    useResearchRevisionHistory(
      projectId,
    )
  const [comparisonOpen, setComparisonOpen] =
  useState(false)

  const dialogRef =
    useRef<HTMLDialogElement | null>(
      null,
    )

  // Keep the current workbench mounted behind
  // a native modal dialog.

  useEffect(() => {
    const dialog =
      dialogRef.current

    if (!dialog) {
      return
    }

    if (!dialog.open) {
      dialog.showModal()
    }

    return () => {
      if (dialog.open) {
        dialog.close()
      }
    }
  }, [])

  // ==========================================================
  // 5. Main history interface
  // ==========================================================

  return (
    <dialog
      ref={dialogRef}
      className="research-studio rh-dialog"
      data-research-theme={preferences.theme}
      aria-label="Workspace revision history"
      onCancel={(event) => {
        event.preventDefault()

        onCancel()
      }}
    >
      {/* Titlebar */}

      <header className="rs-titlebar">
        <button
  type="button"
  className="rs-back-button"
  onClick={onCancel}
  disabled={restorationBusy}
>
  <ArrowLeft size={16} />

  Workbench
</button>

        <span className="rs-title-divider" />

        <span className="rs-title">
          <History size={15} />

          Workspace revision history
        </span>
      <button
  type="button"
  className="rs-tool-button"
  aria-pressed={comparisonOpen}
  disabled={restorationBusy}
  onClick={() => {
    if (
      restoration?.getSnapshot().status
      === 'saving'
    ) {
      return
    }

    setComparisonOpen(
      (previous) => !previous,
    )
  }}
>
  {comparisonOpen
    ? <History size={15} />
    : <GitCompare size={15} />}

  {comparisonOpen
    ? 'Revision history'
    : 'Compare revisions'}
</button>

        <span className="rs-title-end">
          {projectName}
        </span>
      </header>

      {/* ======================================================
          Main history layout
          ====================================================== */}
          {!comparisonOpen && restoration && (
  <ResearchRevisionRestoreControls
    history={history}
    restoration={restoration}
    runSettings={runSettings}
    runConfigurationsVerified={
    runConfigurationsVerified
  }
  />
)}
{comparisonOpen ? (
  <ResearchRevisionComparisonPanel
    key={projectId}
    projectId={projectId}
    history={history}
  />
) : (
  <div className="rh-layout">
        <aside
          className="rh-revisions"
          aria-label="Committed workspace revisions"
          aria-busy={history.loading}
        >
          <div className="rh-revisions-heading">
            <div>
              <h2>
                Revisions
              </h2>

              <small>
                {history.revisions.length}{' '}
                loaded
              </small>
            </div>

            <button
              type="button"
              className="rs-tool-button"
              title="Refresh workspace history"
             disabled={
  history.loading || restorationBusy
}
              onClick={() => {
                void history.refresh()
              }}
            >
              <RefreshCw size={15} />

              Refresh
            </button>
          </div>

          {/* History changed during pagination */}

          {history.headChanged && (
            <div
              className="rh-notice"
              role="status"
            >
              A newer or different server revision
              was detected.

              Refresh history to load the current
              revision list.
            </div>
          )}

          {/* History request errors */}

          {history.error && (
            <div
              className="rh-error"
              role="alert"
            >
              <p>
                {history.error}
              </p>

              <button
                type="button"
                className="rh-action"
                onClick={() => {
                  if (history.page?.hasMore) {
                    void history.loadMore()
                  } else {
                    void history.refresh()
                  }
                }}
              >
                Retry
              </button>
            </div>
          )}

          {/* Initial loading */}

          {history.loading
            && history.revisions.length === 0 && (
              <p
                className="rh-muted-message"
                role="status"
              >
                Loading workspace revisions...
              </p>
            )}

          {/* Empty revision history */}

          {history.page !== null
            && !history.loading
            && history.revisions.length === 0 && (
              <p className="rh-muted-message">
                This project has no committed
                workspace revisions yet.
              </p>
            )}

          {/* Revision list */}

          <div className="rh-revision-list">
            {history.revisions.map((revision) => {
              const current =
                history.page !== null
                && !history.headChanged
                && isCurrentResearchRevision(
                  history.page,
                  revision,
                )

              const selected =
                history.selectedRevision?.id
                === revision.id

              return (
                <button
                  key={revision.id}
                  type="button"
                  disabled={restorationBusy}
                  className={
                    selected
                      ? 'rh-revision-row rh-selected'
                      : 'rh-revision-row'
                  }
                  aria-pressed={selected}
                  onClick={() => {
                    void history.inspect(
                      revision.id,
                    )
                  }}
                >
                  <GitCommitHorizontal
                    size={19}
                    className={
                      current
                        ? 'rh-current-icon'
                        : ''
                    }
                  />

                  <span className="rh-revision-content">
                    <span className="rh-revision-title">
                      <strong>
                        Revision #{revision.revisionNumber}
                      </strong>

                      {current && (
                        <small className="rh-current-label">
                          Current
                        </small>
                      )}
                    </span>

                    <small>
                      {formatDate(
                        revision.createdAtUtc,
                      )}
                    </small>

                    <small>
                      {formatBytes(
                        revision.compressedSizeBytes,
                      )}

                      {' · '}

                      {revision.entryCount}{' '}
                      archive entries
                    </small>
                  </span>
                </button>
              )
            })}
          </div>

          {/* Cursor-based pagination */}

          {history.page?.hasMore
            && !history.headChanged && (
              <div className="rh-pagination">
                <button
                  type="button"
                  className="rh-action"
                  disabled={history.loading}
                  onClick={() => {
                    void history.loadMore()
                  }}
                >
                  {history.loading
                    ? 'Loading...'
                    : 'Load older revisions'}
                </button>
              </div>
            )}
        </aside>

        {/* ====================================================
            Selected historical source
            ==================================================== */}

        <main
          className="rh-preview"
          aria-busy={history.detailLoading}
        >
          {history.detailLoading ? (
            <div
              className="rh-placeholder"
              role="status"
            >
              <History size={32} />

              <p>
                Loading historical workspace...
              </p>
            </div>
          ) : history.detailError ? (
            <div className="rh-placeholder">
              <p role="alert">
                {history.detailError}
              </p>

              <button
                type="button"
                className="rh-action"
                onClick={() => {
                  const revision =
                    history.selectedRevision

                  if (revision) {
                    void history.inspect(
                      revision.id,
                    )
                  }
                }}
              >
                Retry loading revision
              </button>
            </div>
          ) : history.detail ? (
            <HistoricalSnapshotViewer
              key={history.detail.revision.id}
              snapshot={history.detail}
            />
          ) : (
            <div className="rh-placeholder">
              <History size={40} />

              <h2>
                Inspect a committed revision
              </h2>

              <p>
                Select a revision to browse its
                saved files and inspect its source.
              </p>

              <small>
                Your current working copy will
                not be changed.
              </small>
            </div>
          )}
                </main>
      </div>
    )}

      {/* Global history footer */}

      <footer className="rs-statusbar rh-footer">
        <span>
          <Lock size={13} />

          Read-only revision history
        </span>

        <span>
          Active workspace remains unchanged
        </span>
      </footer>
    </dialog>
  )
}
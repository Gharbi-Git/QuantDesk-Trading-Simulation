import {
  useContext,
  useEffect,
  useId,
  useRef,
  useState,
} from 'react'

import { DiffEditor } from '@monaco-editor/react'

import {
  ArrowLeftRight,
  FileCode2,
  Folder,
  GitCompare,
  Lock,
  RefreshCw,
} from 'lucide-react'

import {
  loadResearchRevisionComparison,
} from '../../types/researchRevisionComparison'

import type {
  RevisionChange,
  RevisionChangeKind,
  RevisionComparison,
} from '../../types/researchRevisionComparison'

import type {
  ResearchRevisionHistory,
} from '../../hooks/useResearchRevisionHistory'

import {
  resolveEditorLanguage,
} from '../../types/workspace'

import {
  resolveMonacoTheme,
} from '../../types/preferences'

import {
  ResearchThemeContext,
} from '../settings/ResearchThemeContext'

import './research-revision-comparison.css'

// ============================================================
// 1. Component contracts
// ============================================================

type Props = {
  projectId: string
  history: ResearchRevisionHistory
}

type ComparisonState =
  | { status: 'idle' }
  | { status: 'loading' }
  | { status: 'error'; message: string }
  | {
      status: 'ready'
      comparison: RevisionComparison
    }

const CHANGE_LABELS: Record<RevisionChangeKind, string> = {
  added: 'Added',
  deleted: 'Deleted',
  modified: 'Modified',
  renamed: 'Renamed',
  moved: 'Moved',
  'path-changed': 'Path changed',
  'type-changed': 'Type changed',
}

function changePath(change: RevisionChange): string {
  return change.afterPath ?? change.beforePath ?? ''
}

// ============================================================
// 2. Read-only Monaco source comparison
// ============================================================

function RevisionSourceDiff({
  comparison,
  change,
}: {
  comparison: RevisionComparison
  change: RevisionChange
}) {
  const preferences = useContext(ResearchThemeContext)

  const instanceId = useId()

  const beforeFile =
    change.before?.kind === 'file'
      ? change.before
      : null

  const afterFile =
    change.after?.kind === 'file'
      ? change.after
      : null

  const rootPath =
    'inmemory://quantdesk-revision-diff/'
    + encodeURIComponent(instanceId)
    + '/'
    + encodeURIComponent(comparison.base.id)
    + '/'
    + encodeURIComponent(comparison.target.id)
    + '/'
    + encodeURIComponent(change.id)

  const theme = resolveMonacoTheme(
    preferences.theme,
    'quantdesk-research',
  )

  return (
    <div className="rc-source">
      <div className="rc-source-heading">
        <div>
          <strong>{changePath(change)}</strong>

          {change.kinds.map((kind) => (
            <span
              key={kind}
              className={`rc-change-label rc-${kind}`}
            >
              {CHANGE_LABELS[kind]}
            </span>
          ))}
        </div>

        <span className="rc-readonly">
          <Lock size={13} />
          Read-only
        </span>
      </div>

      <div className="rc-diff-labels">
        <div>
          <strong>
            Base — Revision #{comparison.base.revisionNumber}
          </strong>

          <small>
            {change.beforePath ?? 'Item does not exist'}
          </small>
        </div>

        <div>
          <strong>
            Target — Revision #{comparison.target.revisionNumber}
          </strong>

          <small>
            {change.afterPath ?? 'Item does not exist'}
          </small>
        </div>
      </div>

      {!beforeFile && !afterFile ? (
        <div className="rc-placeholder">
          <Folder size={32} />

          <h3>Folder structure change</h3>

          <p>
            This item has no source content to compare.
          </p>

          <p>
            {change.beforePath ?? '(Not present)'}
            {' → '}
            {change.afterPath ?? '(Not present)'}
          </p>
        </div>
      ) : (
        <div className="rc-monaco">
          <DiffEditor
            key={rootPath}
            height="100%"
            width="100%"

            original={beforeFile?.content ?? ''}
            modified={afterFile?.content ?? ''}

            originalLanguage={resolveEditorLanguage(
              beforeFile?.name
                ?? afterFile?.name
                ?? '',
            )}

            modifiedLanguage={resolveEditorLanguage(
              afterFile?.name
                ?? beforeFile?.name
                ?? '',
            )}

            originalModelPath={`${rootPath}/base`}
            modifiedModelPath={`${rootPath}/target`}

            keepCurrentOriginalModel={false}
            keepCurrentModifiedModel={false}

            theme={theme}

            beforeMount={(monaco) => {
              monaco.editor.defineTheme(
                'quantdesk-research',
                {
                  base: 'vs-dark',
                  inherit: true,
                  rules: [],

                  colors: {
                    'editor.background': '#191b1e',
                    'editor.foreground': '#d4d7dd',
                    'editorLineNumber.foreground': '#626872',
                    'editorLineNumber.activeForeground': '#c8cdd5',
                    'editorCursor.foreground': '#a6c4e8',
                    'editor.lineHighlightBackground': '#ffffff07',
                    'editor.selectionBackground': '#365778',
                    'editorIndentGuide.background1': '#30343a',
                    'editorIndentGuide.activeBackground1': '#505862',
                    'editorWidget.background': '#24272b',
                    'editorWidget.border': '#3b4149',
                  },
                },
              )
            }}

            options={{
              readOnly: true,
              originalEditable: false,
              domReadOnly: true,

              renderSideBySide: true,
              automaticLayout: true,

              ignoreTrimWhitespace: false,
              scrollBeyondLastLine: false,

              editContext: false,

              fontSize: preferences.editor.fontSize,

              minimap: {
                enabled: false,
              },

              renderOverviewRuler: true,
            }}
          />
        </div>
      )}
    </div>
  )
}

// ============================================================
// 3. Main revision comparison panel
// ============================================================

export function ResearchRevisionComparisonPanel({
  projectId,
  history,
}: Props) {
  const [baseId, setBaseId] =
    useState('')

  const [targetId, setTargetId] =
    useState('')

  const [state, setState] =
    useState<ComparisonState>({
      status: 'idle',
    })

  const [selectedChangeId, setSelectedChangeId] =
    useState<string | null>(null)

  const activeRequest =
    useRef<AbortController | null>(null)

  // Cancel pending source retrieval when returning
  // to the normal history browser or workbench.

  useEffect(() => {
    return () => {
      activeRequest.current?.abort()
      activeRequest.current = null
    }
  }, [])

  const base = history.revisions.find(
    (revision) => revision.id === baseId,
  )

  const target = history.revisions.find(
    (revision) => revision.id === targetId,
  )

  const comparison =
    state.status === 'ready'
      ? state.comparison
      : null

  const selectedChange =
    comparison?.changes.find(
      (change) => change.id === selectedChangeId,
    ) ?? null

  const canCompare =
    Boolean(base)
    && Boolean(target)
    && baseId !== targetId
    && state.status !== 'loading'
    && !history.loading

  // ==========================================================
  // 4. Request lifecycle
  // ==========================================================

  function resetComparison(): void {
    activeRequest.current?.abort()
    activeRequest.current = null

    setSelectedChangeId(null)

    setState({
      status: 'idle',
    })
  }

  function selectBase(id: string): void {
    resetComparison()
    setBaseId(id)
  }

  function selectTarget(id: string): void {
    resetComparison()
    setTargetId(id)
  }

  function swapRevisions(): void {
    resetComparison()

    setBaseId(targetId)
    setTargetId(baseId)
  }

  function refresh(): void {
    resetComparison()

    setBaseId('')
    setTargetId('')

    void history.refresh()
  }

  async function compare(): Promise<void> {
    if (
      !base
      || !target
      || !canCompare
      || activeRequest.current !== null
    ) {
      return
    }

    const request = new AbortController()

    activeRequest.current = request

    setSelectedChangeId(null)

    setState({
      status: 'loading',
    })

    try {
      const result =
        await loadResearchRevisionComparison(
          projectId,
          base,
          target,
          request.signal,
        )

      if (
        request.signal.aborted
        || activeRequest.current !== request
      ) {
        return
      }

      activeRequest.current = null

      // Prefer opening a changed source file.
      // Otherwise select the first structural change.

      const firstChange =
        result.changes.find(
          (change) =>
            change.before?.kind === 'file'
            || change.after?.kind === 'file',
        )
        ?? result.changes[0]

      setSelectedChangeId(
        firstChange?.id ?? null,
      )

      setState({
        status: 'ready',

        comparison: result,
      })
    } catch (error) {
      if (
        request.signal.aborted
        || activeRequest.current !== request
      ) {
        return
      }

      request.abort()
      activeRequest.current = null

      setState({
        status: 'error',

        message:
          error instanceof Error
            ? error.message
            : 'Unable to compare workspace revisions.',
      })
    }
  }

  // ==========================================================
  // 5. Comparison interface
  // ==========================================================

  return (
    <section
      className="rc-panel"
      aria-label="Compare workspace revisions"
      aria-busy={state.status === 'loading'}
    >
      <header className="rc-header">
        <div className="rc-heading">
          <GitCompare size={20} />

          <div>
            <h2>Compare workspace revisions</h2>

            <p>
              Inspect source and structural changes
              between two committed revisions.
            </p>
          </div>
        </div>

        <button
          type="button"
          className="rs-tool-button"
          onClick={refresh}
          disabled={history.loading}
        >
          <RefreshCw size={15} />
          Refresh history
        </button>
      </header>

      {/* Revision selection */}

      <div className="rc-controls">
        <label>
          Base revision

          <select
            value={baseId}
            onChange={(event) => {
              selectBase(event.target.value)
            }}
          >
            <option value="">
              Select base revision
            </option>

            {history.revisions.map((revision) => (
              <option
                key={revision.id}
                value={revision.id}
                disabled={revision.id === targetId}
              >
                Revision #{revision.revisionNumber}
              </option>
            ))}
          </select>
        </label>

        <button
          type="button"
          className="rs-tool-button rc-swap"
          title="Swap base and target revisions"
          aria-label="Swap base and target revisions"
          disabled={!base || !target}
          onClick={swapRevisions}
        >
          <ArrowLeftRight size={17} />
        </button>

        <label>
          Target revision

          <select
            value={targetId}
            onChange={(event) => {
              selectTarget(event.target.value)
            }}
          >
            <option value="">
              Select target revision
            </option>

            {history.revisions.map((revision) => (
              <option
                key={revision.id}
                value={revision.id}
                disabled={revision.id === baseId}
              >
                Revision #{revision.revisionNumber}
              </option>
            ))}
          </select>
        </label>

        <button
          type="button"
          className="rs-tool-button rc-compare-button"
          disabled={!canCompare}
          onClick={() => {
            void compare()
          }}
        >
          <GitCompare size={16} />

          {state.status === 'loading'
            ? 'Comparing...'
            : 'Compare'}
        </button>
      </div>

      {/* History pagination */}

      <div className="rc-pagination">
        <span>
          {history.revisions.length} revisions available
        </span>

        {history.page?.hasMore && !history.headChanged && (
          <button
            type="button"
            className="rs-tool-button"
            disabled={history.loading}
            onClick={() => {
              void history.loadMore()
            }}
          >
            {history.loading
              ? 'Loading...'
              : 'Load older revisions'}
          </button>
        )}

        {history.loading && (
          <span role="status">
            Loading revision history...
          </span>
        )}
      </div>

      {history.headChanged && (
        <p
          className="rc-notice"
          role="status"
        >
          The server revision has changed.
          Refresh history to discover newer revisions.
        </p>
      )}

      {history.error && (
        <p className="rc-error" role="alert">
          {history.error}
        </p>
      )}

      {/* Comparison loading */}

      {state.status === 'loading' && (
        <div
          className="rc-placeholder"
          role="status"
        >
          <GitCompare size={32} />

          <p>
            Retrieving and comparing historical source...
          </p>

          <button
            type="button"
            className="rs-tool-button"
            onClick={resetComparison}
          >
            Cancel comparison
          </button>
        </div>
      )}

      {/* Comparison failure */}

      {state.status === 'error' && (
        <div className="rc-placeholder">
          <p role="alert" className="rc-error">
            {state.message}
          </p>

          <button
            type="button"
            className="rs-tool-button"
            disabled={!canCompare}
            onClick={() => {
              void compare()
            }}
          >
            Retry comparison
          </button>
        </div>
      )}

      {/* No comparison selected */}

      {state.status === 'idle' && (
        <div className="rc-placeholder">
          <GitCompare size={40} />

          <h3>Compare two committed revisions</h3>

          <p>
            Select a base and target revision,
            then click Compare.
          </p>

          <small>
            Your editable workspace will remain unchanged.
          </small>
        </div>
      )}

      {/* Comparison results */}

      {comparison && (
        <>
          <div className="rc-summary">
            <span className="rc-added">
              + {comparison.summary.added} added
            </span>

            <span className="rc-modified">
              {comparison.summary.changed} changed
            </span>

            <span className="rc-deleted">
              − {comparison.summary.deleted} deleted
            </span>

            <span>
              {comparison.summary.unchanged} unchanged
            </span>
          </div>

          {comparison.changes.length === 0 ? (
            <div className="rc-placeholder">
              <GitCompare size={36} />

              <h3>No workspace differences</h3>

              <p>
                The selected revisions contain
                identical source and structure.
              </p>
            </div>
          ) : (
            <div className="rc-result-layout">
              <aside
                className="rc-changes"
                aria-label="Changed workspace items"
              >
                <div className="rc-changes-heading">
                  Changed items

                  <span>
                    {comparison.changes.length}
                  </span>
                </div>

                {comparison.changes.map((change) => {
                  const node =
                    change.after ?? change.before

                  const selected =
                    selectedChangeId === change.id

                  return (
                    <button
                      key={change.id}
                      type="button"
                      className={
                        selected
                          ? 'rc-change-row rc-selected'
                          : 'rc-change-row'
                      }
                      aria-pressed={selected}
                      onClick={() => {
                        setSelectedChangeId(change.id)
                      }}
                    >
                      {node?.kind === 'folder'
                        ? <Folder size={16} />
                        : <FileCode2 size={16} />}

                      <span className="rc-change-content">
                        <strong>
                          {changePath(change)}
                        </strong>

                        {change.beforePath
                          && change.afterPath
                          && change.beforePath !== change.afterPath && (
                            <small>
                              From: {change.beforePath}
                            </small>
                          )}

                        <span className="rc-change-tags">
                          {change.kinds.map((kind) => (
                            <span
                              key={kind}
                              className={`rc-change-label rc-${kind}`}
                            >
                              {CHANGE_LABELS[kind]}
                            </span>
                          ))}
                        </span>
                      </span>
                    </button>
                  )
                })}
              </aside>

              {selectedChange ? (
                <RevisionSourceDiff
                  key={selectedChange.id}
                  comparison={comparison}
                  change={selectedChange}
                />
              ) : (
                <div className="rc-placeholder">
                  Select a changed item.
                </div>
              )}
            </div>
          )}
        </>
      )}
    </section>
  )
}
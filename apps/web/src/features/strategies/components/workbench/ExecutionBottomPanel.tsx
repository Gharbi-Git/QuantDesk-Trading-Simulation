import {
  useId,
  useMemo,
  useState,
} from 'react'

import type {
  KeyboardEvent,
} from 'react'

import { X } from 'lucide-react'

import {
  BOTTOM_PANELS,
  nextBottomPanel,
} from '../../types/bottomPanel'

import type {
  BottomPanel,
} from '../../types/bottomPanel'

import type {
  ExecutionEvent,
} from '../../api/researchExecutionEvidence'
import {
  formatExecutionDiagnosticLocation,
  pageExecutionConsole,
  projectExecutionConsole,
} from '../../types/executionConsole'

import type {
  ExecutionConsoleModel,
} from '../../types/executionConsole'
import {
  ExecutionResultPanel,
} from './ExecutionResultPanel'

import type {
  ExecutionResultTarget,
} from '../../types/executionResult'
import {
  ExecutionHistoryPanel,
} from './ExecutionHistoryPanel'

import { consoleBlocks, exportConsole, readableConsoleText } from '../../types/researchConsolePresentation'
import type { ConsoleView } from '../../types/researchConsolePresentation'
import { downloadResearchBlob } from '../../types/researchDownload'
import './execution-bottom-panel.css'

type Props = {
  activePanel: BottomPanel
  height: number
  projectName: string
  saveError: string | null

  executionNotice: string | null
  submissionNotice: string | null
  observationNotice: string | null

  serverExecution: boolean

  executionEvents: readonly ExecutionEvent[]
  observedExecutionId: string | null
  observedState: string | null
  observationInterrupted: boolean
  resultTarget: ExecutionResultTarget | null
  historyProjectId: string

historyCurrentExecutionId: string | null

historyRefreshKey: string

  onRetrySubmission?: () => void
  onRetryObservation?: () => void

  onSelect: (panel: BottomPanel) => void
  onClose: () => void
}

const labels: Record<BottomPanel, string> = {
  output: 'Output',
  problems: 'Problems',
  results: 'Results',
  runs: 'Runs',
}

type PageInfo = {
  page: number
  pageCount: number
  start: number
  end: number
  total: number
}

type EvidencePagerProps = {
  page: PageInfo
  followingLatest: boolean
  onPage: (page: number | null) => void
}

function EvidencePager({
  page,
  followingLatest,
  onPage,
}: EvidencePagerProps) {
  if (page.total === 0) {
    return null
  }

  return (
    <div className="rs-evidence-pagination">
      <span className="rs-output-muted">
        {page.start + 1}–{page.end} of {page.total}
      </span>

      {page.pageCount > 1 && (
        <div className="rs-evidence-pagination-actions">
          <button
            type="button"
            className="rs-evidence-button"
            disabled={page.page === 0}
            onClick={() => onPage(page.page - 1)}
          >
            Older
          </button>

          <button
            type="button"
            className="rs-evidence-button"
            disabled={page.page >= page.pageCount - 1}
            onClick={() => {
              const next = page.page + 1

              onPage(
                next === page.pageCount - 1
                  ? null
                  : next,
              )
            }}
          >
            Newer
          </button>

          <button
            type="button"
            className="rs-evidence-button"
            disabled={followingLatest}
            onClick={() => onPage(null)}
          >
            Latest
          </button>
        </div>
      )}
    </div>
  )
}

function ObservedExecution({
  executionId,
  state,
  interrupted,
}: {
  executionId: string | null
  state: string | null
  interrupted: boolean
}) {
  if (!executionId) return null

  return (
    <div className="rs-evidence-identity">
      <span
        className="rs-evidence-execution-id"
        title={executionId}
      >
        Execution: {executionId}
      </span>

      <span className="rs-evidence-state"
        data-state={state ?? "UNKNOWN"}>
        {interrupted
          ? `Last known: ${state ?? 'Awaiting status'}`
          : state ?? 'Awaiting status'}
      </span>
    </div>
  )
}

const filters: readonly { value: ConsoleView; label: string }[] = [
  { value: 'process', label: 'Console' },
  { value: 'stdout', label: 'stdout' },
  { value: 'stderr', label: 'stderr' },
  { value: 'system', label: 'Lifecycle' },
  { value: 'all', label: 'Raw events' },
]

function ExecutionOutput({ model }: { model: ExecutionConsoleModel }) {
  const [filter, setFilter] = useState<ConsoleView>('process')
  const [search, setSearch] = useState('')
  const [wrap, setWrap] = useState(true)
  const [fullBlock, setFullBlock] = useState<number | null>(null)
  const [message, setMessage] = useState('')
  const [requestedPage, setRequestedPage] = useState<number | null>(null)
  const blocks = useMemo(() => consoleBlocks(model.entries, filter, search), [model.entries, filter, search])
  const page = pageExecutionConsole(blocks, requestedPage)
  const raw = () => exportConsole(blocks, filter)
  return (
    <div className="rs-execution-evidence">
      {model.counts.truncations > 0 && (
        <div className="rs-evidence-truncation" role="status">
          Captured output is incomplete ({model.counts.truncations} truncation event(s)).
        </div>
      )}
      <div className="rs-evidence-toolbar">
        <div className="rs-evidence-filters" role="group" aria-label="Output view">
          {filters.map(option => (
            <button key={option.value} type="button" className="rs-evidence-button"
              aria-pressed={filter === option.value}
              onClick={() => { setFilter(option.value); setRequestedPage(null); setMessage('') }}>
              {option.label}
            </button>
          ))}
        </div>
        <div className="rs-evidence-filters">
          <input className="rs-console-search" type="search" aria-label="Search captured output"
            placeholder="Find in output" value={search}
            onChange={event => { setSearch(event.target.value); setRequestedPage(null); setMessage('') }} />
          <button className="rs-evidence-button" type="button" aria-pressed={wrap}
            onClick={() => setWrap(value => !value)}>Wrap</button>
          <button className="rs-evidence-button" type="button" disabled={!blocks.length} onClick={async () => {
            try { await navigator.clipboard.writeText(raw()); setMessage('Copied raw selected output.') }
            catch { setMessage('Clipboard unavailable. Use Download instead.') }
          }}>Copy</button>
          <button className="rs-evidence-button" type="button" disabled={!blocks.length} onClick={() => {
            downloadResearchBlob(new Blob([raw()], { type: 'text/plain;charset=utf-8' }), 'execution-' + filter + '.txt')
          }}>Download</button>
        </div>
      </div>

      <div className="rs-console-summary">
        <span>{model.counts.stdout} stdout chunks · {model.counts.stderr} stderr chunks</span>
        <span role="status">{message || (search ? blocks.length + ' matching blocks' : '')}</span>
      </div>
      <div className="rs-console-transcript" data-wrap={wrap}>
        {!blocks.length && <div className="rs-execution-empty">
          {search ? 'No matching output.' : filter === 'process'
            ? 'No captured process output yet. Lifecycle shows server state.'
            : 'No events in this view.'}
        </div>}
        {page.items.map(block => (
          <article key={block.sequence} data-kind={block.kind} className="rs-console-block">
            <header><strong>{block.label}</strong>
              <span title={block.occurredAt}>#{block.sequence}{block.lastSequence !== block.sequence ? '–' + block.lastSequence : ''}</span>
            </header>
            <pre>{fullBlock === block.sequence ? readableConsoleText(block, filter) : readableConsoleText(block, filter).slice(0, 24000)}</pre>
            {readableConsoleText(block, filter).length > 24000 && <button type="button" className="rs-evidence-button" onClick={() => setFullBlock(old => old === block.sequence ? null : block.sequence)}>{fullBlock === block.sequence ? 'Collapse long block' : 'Show full block (raw export is unchanged)'}</button>}
          </article>
        ))}
      </div>
      <EvidencePager page={page} followingLatest={requestedPage === null} onPage={setRequestedPage} />
    </div>
  )
}

function ExecutionProblems({
  model,
}: {
  model: ExecutionConsoleModel
}) {
  const [requestedPage, setRequestedPage] =
    useState<number | null>(null)

  const page = pageExecutionConsole(
    model.problems,
    requestedPage,
  )

  if (model.problems.length === 0) {
    return (
      <div className="rs-execution-empty">
        <strong>
          No structured diagnostics received
        </strong>

        <span>
          This does not establish execution success.
          Check the authoritative execution status
          and output.
        </span>
      </div>
    )
  }

  return (
    <div className="rs-execution-evidence">
      <div className="rs-problem-summary">
        <span className="rs-problem-error">
          {model.counts.errors} error(s)
        </span>

        <span>
          {model.counts.warnings} warning(s)
        </span>

        <span>
          {model.counts.info} informational
        </span>
      </div>

      <div
        className="rs-evidence-problems"
        aria-label="Execution diagnostics"
      >
        {page.items.map((problem) => {
          const { diagnostic } = problem

          const location =
            formatExecutionDiagnosticLocation(diagnostic)

          return (
            <article
              key={problem.sequence}
              className="rs-evidence-problem"
              data-severity={diagnostic.severity}
            >
              <div className="rs-evidence-problem-heading">
                <strong>
                  {diagnostic.severity}
                </strong>

                <span>
                  {diagnostic.code}
                </span>

                <span className="rs-output-muted">
                  #{problem.sequence}
                </span>
              </div>

              <pre className="rs-evidence-text">
                {diagnostic.message}
              </pre>

              <div className="rs-evidence-problem-meta">
                <span>
                  Origin: {diagnostic.origin}
                </span>

                {location && (
                  <span>
                    Source: {location}
                  </span>
                )}
              </div>
            </article>
          )
        })}
      </div>

      <EvidencePager
        page={page}
        followingLatest={requestedPage === null}
        onPage={setRequestedPage}
      />
    </div>
  )
}

export function ExecutionBottomPanel({
  activePanel,
  height,
  projectName,
  saveError,

  executionNotice,
  submissionNotice,
  observationNotice,

  serverExecution,

  executionEvents,
  observedExecutionId,
  observedState,
  observationInterrupted,
  resultTarget,
  historyProjectId,
historyCurrentExecutionId,
historyRefreshKey,

  onRetrySubmission,
  onRetryObservation,

  onSelect,
  onClose,
}: Props) {
  const id = useId()

  const model = useMemo(
    () => projectExecutionConsole(executionEvents),
    [executionEvents],
  )

  const tabId = (panel: BottomPanel) =>
    id + '-tab-' + panel

  const panelId = (panel: BottomPanel) =>
    id + '-panel-' + panel

  const evidenceKey =
    observedExecutionId ?? 'no-observed-execution'

  function handleTabKey(
    event: KeyboardEvent<HTMLButtonElement>,
    panel: BottomPanel,
  ) {
    if (
      event.altKey ||
      event.ctrlKey ||
      event.metaKey ||
      event.shiftKey
    ) {
      return
    }

    const next = nextBottomPanel(
      panel,
      event.key,
    )

    if (!next) return

    event.preventDefault()

    onSelect(next)

    document.getElementById(
      tabId(next),
    )?.focus()
  }

  return (
    <section
      className="rs-output rs-execution-panel"
      style={{ height }}
      aria-label="Research execution panel"
    >
      <div className="rs-output-header">
        <div
          className="rs-bottom-tabs"
          role="tablist"
          aria-label="Execution views"
        >
          {BOTTOM_PANELS.map((panel) => (
            <button
              key={panel}
              type="button"
              id={tabId(panel)}
              role="tab"
              aria-selected={activePanel === panel}
              aria-controls={panelId(panel)}
              tabIndex={activePanel === panel ? 0 : -1}
              onClick={() => onSelect(panel)}
              onKeyDown={(event) =>
                handleTabKey(event, panel)
              }
            >
              {labels[panel]}

              {panel === 'problems' &&
                serverExecution &&
                model.problems.length > 0 && (
                  <span className="rs-evidence-tab-count">
                    {model.problems.length}
                  </span>
                )}
            </button>
          ))}
        </div>

        <button
          type="button"
          className="rs-icon-button"
          title="Close bottom panel"
          aria-label="Close bottom panel"
          onClick={onClose}
        >
          <X size={16} />
        </button>
      </div>

      {BOTTOM_PANELS.map((panel) => (
        <div
          key={panel}
          id={panelId(panel)}
          role="tabpanel"
          aria-labelledby={tabId(panel)}
          hidden={activePanel !== panel}
          tabIndex={0}
          className="rs-output-content"
        >
          {panel === 'output' ? (
            <>
              <div className="rs-output-muted">
                Project: {projectName}
              </div>

              {!serverExecution && (
                <div className="rs-execution-notice">
                  Execution requires a server-backed
                  research project.
                </div>
              )}

              {executionNotice && (
                <div
                  className="rs-execution-notice"
                  role="status"
                >
                  {executionNotice}
                </div>
              )}

              {serverExecution && submissionNotice && !resultTarget && (
                <div
                  className="rs-execution-notice"
                  role="status"
                >
                  {submissionNotice}
                </div>
              )}

              {serverExecution && onRetrySubmission && (
                <button
                  type="button"
                  className="rs-evidence-button rs-evidence-retry"
                  onClick={onRetrySubmission}
                >
                  Retry original submission
                </button>
              )}

              {serverExecution && observationNotice && !resultTarget && (
                <div
                  className="rs-execution-notice"
                  role="status"
                >
                  {observationNotice}
                </div>
              )}

              {serverExecution && onRetryObservation && (
                <button
                  type="button"
                  className="rs-evidence-button rs-evidence-retry"
                  onClick={onRetryObservation}
                >
                  Retry observation
                </button>
              )}

              {saveError && (
                <div className="rs-save-error">
                  {saveError}
                </div>
              )}

              {serverExecution && (
                <>
                  <ObservedExecution
                    executionId={observedExecutionId}
                    state={observedState}
                    interrupted={observationInterrupted}
                  />

                  {resultTarget && <div className="rs-console-completion">
                    <span>Terminal evidence available</span>
                    <button type="button" className="rs-evidence-button" onClick={() => onSelect('results')}>Inspect results</button>
                  </div>}
                  <ExecutionOutput
                    key={evidenceKey}
                    model={model}
                  />
                </>
              )}
            </>
          ) : panel === 'problems' ? (
            serverExecution ? (
              <>
                <ObservedExecution
                  executionId={observedExecutionId}
                  state={observedState}
                  interrupted={observationInterrupted}
                />

                <ExecutionProblems
                  key={evidenceKey}
                  model={model}
                />
              </>
            ) : (
              <div className="rs-execution-empty">
                Execution requires a server-backed
                research project.
              </div>
            )
          )  : panel === 'results' ? (
  <ExecutionResultPanel
    target={serverExecution ? resultTarget : null}
    active={activePanel === "results"}
  />
 ) : serverExecution ? (
  <ExecutionHistoryPanel
    key={historyProjectId}
    projectId={historyProjectId}
    active={activePanel === 'runs'}
    currentExecutionId={
      historyCurrentExecutionId
    }
    refreshKey={
      historyRefreshKey
    }
  />
) : (
  <div className="rs-execution-empty">
    Execution history requires a server-backed
    research project.
  </div>
)}
        </div>
      ))}
    </section>
  )
}

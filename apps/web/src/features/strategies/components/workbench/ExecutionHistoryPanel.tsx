import {
  useEffect,
  useMemo,
  useState,
  useSyncExternalStore,
} from 'react'

import {
  RefreshCw,
} from 'lucide-react'

import {
  researchExecutionApi,
} from '../../api/researchExecutionApi'

import {
  createExecutionHistoryController,
  DEFAULT_EXECUTION_HISTORY_LIMIT,
  findExecutionHistoryEntry,
} from '../../types/executionHistory'

import {
  createHistoricalExecutionResultTarget,
} from '../../types/executionResult'

import {
  ExecutionResultPanel,
} from './ExecutionResultPanel'

import './execution-history-panel.css'

type Props = {
  projectId: string

  active: boolean

  currentExecutionId: string | null

  refreshKey: string
}

const HISTORY_LIMITS = [
  50,
  100,
  200,
] as const

export function ExecutionHistoryPanel({
  projectId,
  active,
  currentExecutionId,
  refreshKey,
}: Props) {
  const [controller] = useState(
    () => createExecutionHistoryController(
      researchExecutionApi,
    ),
  )

  const [limit, setLimit] = useState(
    DEFAULT_EXECUTION_HISTORY_LIMIT,
  )

  const [selectedExecutionId, setSelectedExecutionId] =
    useState<string | null>(null)

  const state = useSyncExternalStore(
    controller.subscribe,
    controller.getSnapshot,
    controller.getSnapshot,
  )

  useEffect(() => {
    if (!active) {
      return
    }

    void controller.load(
      projectId,
      limit,
    )

    return () => {
      controller.clear()
    }
  }, [
    controller,
    active,
    projectId,
    limit,
    refreshKey,
  ])

  const visibleState =
    state.phase !== 'idle' &&
    state.projectId === projectId &&
    state.limit === limit
      ? state
      : null

  const entries =
    visibleState?.entries ?? []

  const selectedEntry =
    findExecutionHistoryEntry(
      entries,
      selectedExecutionId,
    )

  const historicalResultTarget =
    useMemo(
      () => {
        if (!selectedEntry) {
          return null
        }

        return createHistoricalExecutionResultTarget(
          selectedEntry.status,
          {
            projectId,

            revisionId:
              selectedEntry.revisionId,

            entryPointFileId:
              selectedEntry.entryPointFileId,

            entryPointPath:
              selectedEntry.entryPointPath,
          },
        )
      },
      [
        selectedEntry,
        projectId,
      ],
    )

  if (!active) {
    return null
  }

  const loading =
    visibleState === null ||
    visibleState.phase === 'loading'

  return (
    <div className="rs-history-view">
      <div className="rs-history-toolbar">
        <strong>
          Execution history
        </strong>

        <div className="rs-history-toolbar-actions">
          <select
            className="rs-history-limit"
            aria-label="Execution history limit"
            value={limit}
            onChange={(event) => {
              setLimit(
                Number(event.target.value),
              )
            }}
          >
            {HISTORY_LIMITS.map(
              (value) => (
                <option
                  key={value}
                  value={value}
                >
                  Latest {value}
                </option>
              ),
            )}
          </select>

          <button
            type="button"
            className="rs-evidence-button"
            title="Refresh execution history"
            aria-label="Refresh execution history"
            disabled={loading}
            onClick={() => {
              void controller.load(
                projectId,
                limit,
              )
            }}
          >
            <RefreshCw size={14} />

            Refresh
          </button>
        </div>
      </div>

      {loading && (
        <div
          className="rs-output-muted"
          role="status"
        >
          {
            entries.length > 0
              ? 'Refreshing execution history...'
              : 'Loading execution history...'
          }
        </div>
      )}

      {visibleState?.phase === 'error' && (
        <div
          className="rs-history-error"
          role="status"
        >
          <strong>
            {
              visibleState.reason === 'timeout'
                ? 'History request timed out.'
                : 'Unable to retrieve execution history.'
            }
          </strong>

          {entries.length > 0 && (
            <span>
              Previously retrieved entries are shown
              and may be outdated.
            </span>
          )}

          <span>
            Use Refresh to retry.
          </span>
        </div>
      )}

      {visibleState?.phase === 'ready' &&
        entries.length === 0 && (
          <div className="rs-execution-empty">
            <strong>
              No executions recorded
            </strong>

            <span>
              Executions admitted for this project
              will appear in the persistent history.
            </span>
          </div>
        )}

      {entries.length > 0 && (
        <>
          <div className="rs-output-muted">
            {entries.length}
            {' '}
            execution(s) returned.

            {' '}

            History is limited to the latest {limit}.
          </div>

          <div
            className="rs-history-list"
            aria-label="Recorded executions"
          >
            {entries.map((entry) => {
              const executionId =
                entry.status.executionId

              return (
                <button
                  key={executionId}
                  type="button"
                  className="rs-history-row"
                  aria-pressed={
                    selectedExecutionId === executionId
                  }
                  title={executionId}
                  onClick={() => {
                    setSelectedExecutionId(
                      executionId,
                    )
                  }}
                >
                  <span className="rs-history-entry-heading">
                    <span className="rs-history-entry-path">
                      {entry.entryPointPath}
                    </span>

                    <span
                      className="rs-history-status"
                      data-state={entry.status.state}
                    >
                      {entry.status.state}
                    </span>
                  </span>

                  <span className="rs-history-entry-meta">
                    <span>
                      {entry.status.submittedAt}
                    </span>

                    {executionId === currentExecutionId && (
                      <span className="rs-history-current">
                        Current workbench execution
                      </span>
                    )}
                  </span>
                </button>
              )
            })}
          </div>
        </>
      )}

      {selectedEntry && (
        <section className="rs-history-selected">
          <div className="rs-history-selected-heading">
            <strong>
              Selected execution
            </strong>

            <button
              type="button"
              className="rs-evidence-button"
              onClick={() => {
                setSelectedExecutionId(null)
              }}
            >
              Close details
            </button>
          </div>

          <dl className="rs-history-selected-details">
            <div>
              <dt>
                Execution ID
              </dt>

              <dd>
                {selectedEntry.status.executionId}
              </dd>
            </div>

            <div>
              <dt>
                Recorded state
              </dt>

              <dd>
                {selectedEntry.status.state}
              </dd>
            </div>

            <div>
              <dt>
                Revision
              </dt>

              <dd>
                {selectedEntry.revisionId}
              </dd>
            </div>

            <div>
              <dt>
                Entry point
              </dt>

              <dd>
                {selectedEntry.entryPointPath}
              </dd>
            </div>

            <div>
              <dt>
                State revision
              </dt>

              <dd>
                {selectedEntry.status.stateRevision}
              </dd>
            </div>

            <div>
              <dt>
                Last state change
              </dt>

              <dd>
                {selectedEntry.status.stateChangedAt}
              </dd>
            </div>

            <div>
              <dt>
                Result ID
              </dt>

              <dd>
                {
                  selectedEntry.status.resultId ??
                    'Not available'
                }
              </dd>
            </div>
          </dl>

          {historicalResultTarget ? (
            <ExecutionResultPanel
              target={historicalResultTarget}
            />
          ) : (
            <div className="rs-execution-empty">
              <strong>
                No terminal result in this snapshot
              </strong>

              <span>
                Refresh history to obtain the latest
                recorded execution state.
              </span>
            </div>
          )}
        </section>
      )}
    </div>
  )
}
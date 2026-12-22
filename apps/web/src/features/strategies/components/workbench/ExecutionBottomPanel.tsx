
import { useId } from 'react'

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

import './execution-bottom-panel.css'

type Props = {
  activePanel: BottomPanel

  height: number

  projectName: string

  saveError: string | null

  executionNotice: string

  submissionNotice?: string

  observationNotice?: string

  serverExecution?: boolean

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

const emptyStates = {
  problems: {
    title: 'No execution diagnostics',
    detail:
      'Python errors and warnings will appear here after execution.',
  },

  results: {
    title: 'No research results',
    detail:
      'Structured numerical results and artifacts will appear here.',
  },

  runs: {
    title: 'No execution history',
    detail:
      'Previous executions will appear here when available.',
  },
} as const

export function ExecutionBottomPanel({
  activePanel,
  height,
  projectName,
  saveError,
  executionNotice,
  submissionNotice = '',
  observationNotice = '',
  serverExecution = false,
  onRetrySubmission,
  onRetryObservation,
  onSelect,
  onClose,
}: Props) {
  const id = useId()

  const tabId = (panel: BottomPanel) =>
    id + '-tab-' + panel

  const panelId = (panel: BottomPanel) =>
    id + '-panel-' + panel

  function handleTabKey(
    event: KeyboardEvent<HTMLButtonElement>,
    panel: BottomPanel,
  ) {
    if (
      event.altKey
      || event.ctrlKey
      || event.metaKey
      || event.shiftKey
    ) {
      return
    }

    const next = nextBottomPanel(
      panel,
      event.key,
    )

    if (!next) {
      return
    }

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
          {BOTTOM_PANELS.map(panel => (
            <button
              key={panel}
              type="button"
              id={tabId(panel)}
              role="tab"
              aria-selected={
                activePanel === panel
              }
              aria-controls={panelId(panel)}
              tabIndex={
                activePanel === panel ? 0 : -1
              }
              onClick={() => onSelect(panel)}
              onKeyDown={event =>
                handleTabKey(event, panel)
              }
            >
              {labels[panel]}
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

      {BOTTOM_PANELS.map(panel => (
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
              <div>
                Research workspace initialized.
              </div>

              <div className="rs-output-muted">
                Project: {projectName}
              </div>

              <div className="rs-output-muted">
                {serverExecution
                  ? 'Server SCRIPT submission and lifecycle observation available.'
                  : 'Execution requires a server-backed project.'}
              </div>

              {executionNotice && (
                <div
                  className="rs-execution-notice"
                  role="status"
                >
                  {executionNotice}
                </div>
              )}

              {submissionNotice && (
                <div
                  className="rs-execution-notice"
                  role="status"
                  aria-live="polite"
                >
                  {submissionNotice}
                </div>
              )}

              {observationNotice && (
                <div
                  className="rs-execution-notice"
                  role="status"
                  aria-live="polite"
                >
                  {observationNotice}
                </div>
              )}

              {onRetrySubmission && (
                <button
                  type="button"
                  className="rp-secondary"
                  onClick={onRetrySubmission}
                >
                  Retry original submission
                </button>
              )}

              {onRetryObservation && (
                <button
                  type="button"
                  className="rp-secondary"
                  onClick={onRetryObservation}
                >
                  Retry execution observation
                </button>
              )}

              {saveError && (
                <div className="rs-save-error">
                  {saveError}
                </div>
              )}
            </>
          ) : (
            <div className="rs-execution-empty">
              <strong>
                {emptyStates[panel].title}
              </strong>

              <span>
                {emptyStates[panel].detail}
              </span>

              <span>
                {serverExecution
                  ? 'Detailed evidence presentation will be added separately.'
                  : 'Server-backed execution is required.'}
              </span>
            </div>
          )}
        </div>
      ))}
    </section>
  )
}

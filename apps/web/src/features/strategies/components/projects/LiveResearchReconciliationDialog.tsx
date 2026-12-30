import {
  useContext,
  useEffect,
  useRef,
} from 'react'

import {
  ArrowLeft,
  GitMerge,
  RefreshCw,
} from 'lucide-react'

import {
  ResearchThemeContext,
} from '../settings/ResearchThemeContext'

import {
  ResearchReconciliationPanel,
} from './ResearchReconciliationPanel'

import type {
  LiveWorkspaceReconciliation,
} from '../../hooks/useLiveWorkspaceReconciliation'

type Props = {
  reconciliation: LiveWorkspaceReconciliation
}

export function LiveResearchReconciliationDialog({
  reconciliation,
}: Props) {
  const dialogRef =
    useRef<HTMLDialogElement>(null)

  const preferences =
    useContext(ResearchThemeContext)

  const { state } = reconciliation

  // ==========================================================
  // Modal lifecycle
  // ==========================================================

  useEffect(() => {
    const dialog = dialogRef.current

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
  // Modal content
  // ==========================================================

  return (
    <dialog
      ref={dialogRef}

      aria-label="Resolve live workspace conflict"

      onCancel={(event) => {
        event.preventDefault()

        reconciliation.cancel()
      }}

      style={{
        position: 'fixed',

        inset: 0,

        margin: 0,

        padding: 0,

        width: '100%',

        height: '100%',

        maxWidth: 'none',

        maxHeight: 'none',

        border: 0,

        borderRadius: 0,

        overflow: 'hidden',
      }}
    >
      {state.phase === 'review' ? (
        <ResearchReconciliationPanel
          session={state.session}

          onCancel={reconciliation.cancel}

          backLabel="Workbench"
        />
      ) : (
        <div
          className="research-studio"
          data-research-theme={preferences.theme}
        >
          <header className="rs-titlebar">
            <button
              type="button"
              className="rs-back-button"
              onClick={reconciliation.cancel}
            >
              <ArrowLeft size={16} />
              Workbench
            </button>

            <span className="rs-title-divider" />

            <span className="rs-title">
              Resolve workspace conflict
            </span>
          </header>

          <main className="rp-main">
            <div className="rp-content">
              <div className="rp-heading">
                <div>
                  <h1>
                    <GitMerge size={24} />
                    {' '}
                    Live workspace reconciliation
                  </h1>

                  <p>
                    Your current working copy
                    remains available.
                  </p>
                </div>
              </div>

              {state.phase === 'preparing' && (
                <div role="status">
                  <p>
                    Retrieving the latest server revision,
                    comparing source and preserving
                    the original working copy...
                  </p>

                  <button
                    type="button"
                    className="rp-secondary"
                    onClick={reconciliation.cancel}
                  >
                    Cancel
                  </button>
                </div>
              )}

              {state.phase === 'error' && (
                <>
                  <div
                    className="rp-error"
                    role="alert"
                  >
                    {state.message}
                  </div>

                  <p>
                    Your source has not been replaced.
                    Retry preparation, or return to
                    the workbench.
                  </p>

                  <div className="rp-form-actions">
                    <button
                      type="button"
                      className="rp-secondary"
                      onClick={reconciliation.cancel}
                    >
                      Return to workbench
                    </button>

                    <button
                      type="button"
                      className="rp-primary"
                      onClick={reconciliation.retry}
                    >
                      <RefreshCw size={15} />
                      Retry
                    </button>
                  </div>
                </>
              )}
            </div>
          </main>
        </div>
      )}
    </dialog>
  )
}
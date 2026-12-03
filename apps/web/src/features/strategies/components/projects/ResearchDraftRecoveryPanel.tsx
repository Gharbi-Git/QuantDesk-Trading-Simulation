import {
  useEffect,
  useRef,
  useState,
} from 'react'

import {
  ArrowLeft,
  Database,
  GitMerge,
  History,
  RefreshCw,
  Trash2,
} from 'lucide-react'

import type {
  PreparedDraftReconciliation,
  ResearchDraftRecovery,
} from '../../hooks/useResearchDraftRecovery'

import {
  ResearchReconciliationPanel,
} from './ResearchReconciliationPanel'

import './project-manager.css'

type Props = {
  projectName: string
  revisionNumber: number
  recovery: ResearchDraftRecovery
  onExit: () => void
}

function formatDate(
  value: string,
): string {
  return new Intl.DateTimeFormat(
    undefined,
    {
      dateStyle: 'medium',
      timeStyle: 'short',
    },
  ).format(new Date(value))
}

export function ResearchDraftRecoveryPanel({
  projectName,
  revisionNumber,
  recovery,
  onExit,
}: Props) {
  const checking =
    recovery.phase === 'checking'

  const [session, setSession] =
    useState<PreparedDraftReconciliation | null>(
      null,
    )

  const [preparing, setPreparing] =
    useState(false)

  const [preparationError, setPreparationError] =
    useState<string | null>(null)

  const activeRequest =
    useRef<AbortController | null>(null)

  const busy =
    recovery.busy || preparing

  // ==========================================================
  // 1. Cancel outstanding reconciliation reads
  // ==========================================================

  useEffect(() => {
    return () => {
      activeRequest.current?.abort()
      activeRequest.current = null
    }
  }, [])

  function cancelReconciliation(): void {
    activeRequest.current?.abort()
    activeRequest.current = null

    setPreparing(false)
    setSession(null)
    setPreparationError(null)
  }

  // ==========================================================
  // 2. Prepare a stale draft reconciliation
  // ==========================================================

  async function reconcile(
    draftId: string,
  ): Promise<void> {
    if (
      busy
      || checking
      || activeRequest.current !== null
    ) {
      return
    }

    const controller =
      new AbortController()

    activeRequest.current = controller

    setPreparing(true)
    setPreparationError(null)

    try {
      const prepared =
        await recovery.prepareReconciliation(
          draftId,
          controller.signal,
        )

      if (
        controller.signal.aborted
        || activeRequest.current !== controller
      ) {
        return
      }

      setSession(prepared)
      setPreparing(false)

      // Keep the cancellation signal alive until
      // reconciliation is applied or cancelled.
    } catch (exception) {
      if (
        controller.signal.aborted
        || activeRequest.current !== controller
      ) {
        return
      }

      activeRequest.current = null

      setPreparationError(
        exception instanceof Error
          ? exception.message
          : 'The recovery draft could not be reconciled.',
      )

      setPreparing(false)
    }
  }

  // ==========================================================
  // 3. Render the prepared conflict resolution session
  // ==========================================================

  if (session) {
    return (
      <ResearchReconciliationPanel
        session={session}
        onCancel={cancelReconciliation}
      />
    )
  }

  // ==========================================================
  // 4. Recovery candidate discovery interface
  // ==========================================================

  return (
    <div className="research-studio">
      <header className="rs-titlebar">
        <button
          type="button"
          className="rs-back-button"
          disabled={busy}
          onClick={onExit}
        >
          <ArrowLeft size={16} />
          Projects
        </button>

        <span className="rs-title-divider" />

        <span className="rs-title">
          {projectName}
        </span>
      </header>

      <main className="rp-main">
        <div className="rp-content">
          <div className="rp-heading">
            <div>
              <h1>Workspace recovery</h1>

              <p>
                <History size={16} />
                {' '}
                Recover source that was not
                committed to the server.
              </p>
            </div>
          </div>

          <p>
            <Database size={15} />
            {' '}
            Current server revision:
            {' '}
            <strong>
              #{revisionNumber}
            </strong>
          </p>

          {checking ? (
            <p role="status">
              Checking browser recovery drafts...
            </p>
          ) : (
            <>
              {recovery.error && (
                <div
                  className="rp-error"
                  role="alert"
                >
                  {recovery.error}

                  <p>
                    You can continue with the
                    saved server version.
                  </p>
                </div>
              )}

              {preparationError && (
                <div
                  className="rp-error"
                  role="alert"
                >
                  {preparationError}

                  <p>
                    Your existing recovery drafts
                    have not been modified.
                  </p>
                </div>
              )}

              {preparing && (
                <div
                  role="status"
                  style={{
                    margin: '16px 0',
                  }}
                >
                  <p>
                    Retrieving historical revision
                    and preparing reconciliation...
                  </p>

                  <button
                    type="button"
                    className="rp-secondary"
                    onClick={
                      cancelReconciliation
                    }
                  >
                    Cancel preparation
                  </button>
                </div>
              )}

              {recovery.candidates.length > 0 && (
                <>
                  <p>
                    Unsaved recovery drafts were
                    found. Recover compatible
                    source directly or reconcile
                    drafts based on older revisions.
                  </p>

                  <p>
                    A draft may belong to another
                    browser tab. Recovering it
                    creates an independent
                    working copy.
                  </p>

                  <div className="rp-table-container">
                    <table className="rp-table">
                      <thead>
                        <tr>
                          <th scope="col">
                            Last updated
                          </th>

                          <th scope="col">
                            Base revision
                          </th>

                          <th scope="col">
                            Files
                          </th>

                          <th scope="col">
                            Status
                          </th>

                          <th scope="col">
                            Actions
                          </th>
                        </tr>
                      </thead>

                      <tbody>
                        {recovery.candidates.map(
                          ({ draft, compatibility }) => (
                            <tr key={draft.draftId}>
                              <td>
                                {formatDate(
                                  draft.updatedAtUtc,
                                )}
                              </td>

                              <td>
                                #{draft.baseRevisionNumber}
                              </td>

                              <td>
                                {
                                  draft.nodes.filter(
                                    (node) =>
                                      node.kind === 'file',
                                  ).length
                                }
                              </td>

                              <td>
                                {compatibility === 'compatible'
                                  ? 'Compatible'
                                  : 'Reconciliation required'}
                              </td>

                              <td>
                                <div className="rp-row-actions">
                                  {compatibility === 'compatible' ? (
                                    <button
                                      type="button"
                                      className="rp-open"
                                      disabled={busy}
                                      onClick={() => {
                                        recovery.recover(
                                          draft.draftId,
                                        )
                                      }}
                                    >
                                      Recover
                                    </button>
                                  ) : (
                                    <button
                                      type="button"
                                      className="rp-open"
                                      disabled={
                                        busy
                                        || compatibility !== 'stale'
                                      }
                                      onClick={() => {
                                        void reconcile(
                                          draft.draftId,
                                        )
                                      }}
                                    >
                                      <GitMerge size={15} />
                                      Reconcile
                                    </button>
                                  )}

                                  <button
                                    type="button"
                                    className="rp-delete"
                                    disabled={busy}
                                    aria-label="Delete recovery draft"
                                    title="Delete recovery draft"
                                    onClick={() => {
                                      const confirmed =
                                        window.confirm(
                                          'Permanently delete this browser recovery draft? '
                                          + 'It may belong to another open tab. '
                                          + 'Saved server revisions will not be affected.',
                                        )

                                      if (confirmed) {
                                        void recovery.discard(
                                          draft.draftId,
                                        )
                                      }
                                    }}
                                  >
                                    <Trash2 size={15} />
                                  </button>
                                </div>
                              </td>
                            </tr>
                          ),
                        )}
                      </tbody>
                    </table>
                  </div>

                  <small>
                    Reconciliation combines
                    independent source changes.
                    Conflicting file and folder
                    changes require explicit
                    decisions before application.
                  </small>
                </>
              )}

              <div
                className="rp-form-actions"
                style={{
                  marginTop: '24px',
                }}
              >
                <button
                  type="button"
                  className="rp-secondary"
                  disabled={busy}
                  onClick={() => {
                    setPreparationError(null)

                    recovery.retryDiscovery()
                  }}
                >
                  <RefreshCw size={15} />
                  Refresh drafts
                </button>

                <button
                  type="button"
                  className="rp-primary"
                  disabled={busy}
                  onClick={
                    recovery.continueWithSavedVersion
                  }
                >
                  Continue with saved workspace
                </button>
              </div>
            </>
          )}
        </div>
      </main>
    </div>
  )
}
import {
  ArrowLeft,
  Database,
  History,
  RefreshCw,
  Trash2,
} from 'lucide-react'

import type {
  ResearchDraftRecovery,
} from '../../hooks/useResearchDraftRecovery'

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

  return (
    <div className="research-studio">
      <header className="rs-titlebar">
        <button
          type="button"
          className="rs-back-button"
          disabled={recovery.busy}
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

              {recovery.candidates.length > 0 && (
                <>
                  <p>
                    Unsaved recovery drafts were found.
                    Choose a compatible draft to restore,
                    or continue with the saved workspace.
                  </p>

                  <p>
                    A draft may belong to another
                    browser tab. Recovering it creates
                    an independent working copy.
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
                                  : 'Newer server revision — preserved'}
                              </td>

                              <td>
                                <div className="rp-row-actions">
                                  <button
                                    type="button"
                                    className="rp-open"
                                    disabled={
                                      recovery.busy
                                      || compatibility
                                        !== 'compatible'
                                    }
                                    onClick={() => {
                                      recovery.recover(
                                        draft.draftId,
                                      )
                                    }}
                                  >
                                    Recover
                                  </button>

                                  <button
                                    type="button"
                                    className="rp-delete"
                                    disabled={
                                      recovery.busy
                                    }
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
                    Drafts based on older revisions
                    cannot be applied automatically.
                    They remain available for
                    future conflict reconciliation.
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
                  disabled={recovery.busy}
                  onClick={
                    recovery.retryDiscovery
                  }
                >
                  <RefreshCw size={15} />
                  Refresh drafts
                </button>

                <button
                  type="button"
                  className="rp-primary"
                  disabled={recovery.busy}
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
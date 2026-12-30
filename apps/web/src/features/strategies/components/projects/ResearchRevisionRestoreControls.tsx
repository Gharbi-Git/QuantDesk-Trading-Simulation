import {
  useState,
  useSyncExternalStore,
} from 'react'

import {
  AlertTriangle,
  CheckCircle2,
  RotateCcw,
  X,
} from 'lucide-react'

import {
  canRestoreResearchRevision,
} from '../../hooks/useServerResearchWorkspace'

import type {
  ServerResearchWorkspace,
  ServerWorkspaceState,
} from '../../hooks/useServerResearchWorkspace'

import type {
  HistoricalSnapshot,
  ResearchRevisionHistory,
} from '../../hooks/useResearchRevisionHistory'

import {
  isRunnablePythonFile,
} from '../../types/runConfigurations'

import type {
  ProjectExecutionSettings,
} from '../../types/runConfigurations'

import './research-revision-restore.css'

// ============================================================
// 1. Component contracts
// ============================================================

export type ResearchRevisionRestoration = Pick<
  ServerResearchWorkspace,

  | 'getSnapshot'
  | 'subscribe'
  | 'restoreRevision'
> & Partial<Pick<ServerResearchWorkspace, 'refreshAfterRun'>>

type Props = {
  history: ResearchRevisionHistory

  restoration: ResearchRevisionRestoration

  runSettings: ProjectExecutionSettings
  runConfigurationsVerified?: boolean
}

type Confirmation = {
  expected: ServerWorkspaceState

  source: HistoricalSnapshot
}

type RestoreNotice = {
  tone: 'success' | 'error'

  message: string
}

// ============================================================
// 2. Eligibility helpers
// ============================================================

function historyMatchesWorkspace(
  history: ResearchRevisionHistory,

  workspace: ServerWorkspaceState,
): boolean {
  const page = history.page

  const revision =
    workspace.baseline?.revision

  return (
    page !== null
    && revision != null
    && page.currentRevisionId !== null
    && !history.headChanged
    && page.projectId.toLowerCase()
      === workspace.projectId.toLowerCase()
    && page.currentRevisionId.toLowerCase()
      === revision.id.toLowerCase()
    && page.currentRevisionNumber
      === revision.revisionNumber
  )
}

// ============================================================
// 3. Revision restoration controls
// ============================================================

export function ResearchRevisionRestoreControls({
  history,

  restoration,

  runSettings,
  runConfigurationsVerified = false,

}: Props) {
  const workspace = useSyncExternalStore(
    restoration.subscribe,

    restoration.getSnapshot,

    restoration.getSnapshot,
  )

  const [confirmation, setConfirmation] =
    useState<Confirmation | null>(null)

  const [notice, setNotice] =
    useState<RestoreNotice | null>(null)

  const source = history.detail

  const currentRevision =
    workspace.baseline?.revision ?? null

  const busy =
    workspace.status === 'saving'

  const matchesHead =
    historyMatchesWorkspace(
      history,
      workspace,
    )

  const eligible =
    source !== null
    && matchesHead
    && !history.loading
    && !history.detailLoading
    && canRestoreResearchRevision(
      workspace,
      source,
    )

  // A confirmation becomes invalid if the
  // selected revision or workspace state changes.

  const confirming =
    confirmation !== null
    && confirmation.expected === workspace
    && confirmation.source === source
    && eligible

  // Identify invalid run configuration targets
  // without removing or modifying configurations.

  const invalidConfigurations =
    source === null
      ? []
      : runSettings.configurations.filter(
          (configuration) =>
            !isRunnablePythonFile(
              source.nodes.find(
                (node) =>
                  node.id
                  === configuration.entryPointFileId,
              ),
            ),
        )

  // ==========================================================
  // 4. Explain unavailable restoration
  // ==========================================================

  function unavailableReason(): string {
    if (busy) {
      return 'A workspace save is in progress.'
    }

    if (workspace.requiresReload) {
      return (
        'The workspace must be refreshed or '
        + 'reconciled with the server first.'
      )
    }

    if (workspace.dirty) {
      return (
        'Return to the workbench and save or '
        + 'resolve your unsaved changes first.'
      )
    }

    if (
      workspace.status !== 'ready'
      || currentRevision === null
    ) {
      return (
        'The active server workspace is not ready '
        + 'for restoration.'
      )
    }

    if (history.loading || history.detailLoading) {
      return 'Historical workspace data is loading.'
    }

    if (!matchesHead) {
      return (
        'History and the active workspace refer to '
        + 'different current revisions. Return to the '
        + 'workbench and refresh or reopen the project.'
      )
    }

    if (
      source
      && source.revision.revisionNumber
        >= currentRevision.revisionNumber
    ) {
      return 'Select an earlier committed revision.'
    }

    return (
      'The selected revision is not eligible '
      + 'for restoration.'
    )
  }

  // ==========================================================
  // 5. Begin explicit confirmation
  // ==========================================================

  function beginRestore(): void {
    if (
      !eligible
      || source === null
      || restoration.getSnapshot() !== workspace
    ) {
      return
    }

    setNotice(null)

    setConfirmation({
      expected: workspace,

      source,
    })
  }

  function cancelConfirmation(): void {
    setConfirmation(null)
  }

  // ==========================================================
  // 6. Execute the confirmed restoration
  // ==========================================================

  async function confirmRestore(): Promise<void> {
    if (
      !confirming
      || confirmation === null
      || restoration.getSnapshot()
        !== confirmation.expected
    ) {
      setConfirmation(null)

      setNotice({
        tone: 'error',

        message:
          'The workspace or selected revision changed. '
          + 'Review the latest state before restoring.',
      })

      return
    }

    const operation = confirmation

    const previousRevisionNumber =
      operation.expected.baseline
        ?.revision?.revisionNumber ?? 0

    setConfirmation(null)
    setNotice(null)

    const succeeded =
      await restoration.restoreRevision(
        operation.expected,

        operation.source,
      )

    const latest =
      restoration.getSnapshot()

    if (!succeeded) {
      const errorMessage =
        latest.error?.message
        ?? 'Restoration was rejected because the workspace state changed.'

      setNotice({
        tone: 'error',

        message:
          latest.requiresReload
            ? (
                errorMessage
                + ' The current working copy was preserved. '
                + 'Reconcile or reload the workspace before '
                + 'attempting another save or restoration.'
              )
            : errorMessage,
      })

      return
    }

    const nextRevisionNumber =
      latest.baseline
        ?.revision?.revisionNumber
      ?? previousRevisionNumber

    const restoredNumber =
      operation.source.revision.revisionNumber

    setNotice({
      tone: 'success',

      message:
        nextRevisionNumber === previousRevisionNumber
          ? (
              `Revision #${restoredNumber} contains `
              + 'the same workspace source as the current '
              + 'revision. No new revision was required.'
            )
          : (
              `Restored source from revision #${restoredNumber} `
              + `as revision #${nextRevisionNumber}. `
              + 'All previous revisions remain available.'
            ),
    })

    // The workbench already received the new
    // confirmed baseline from the controller.
    //
    // Refresh only the read-only history catalog.

    await history.refresh()
  }

  // No restoration controls are needed until
  // the user has selected historical source.

  if (
    source === null
    && notice === null
    && !busy
  ) {
    return null
  }

  // ==========================================================
  // 7. Restoration presentation
  // ==========================================================

  return (
    <section
      className="rr-restore"
      aria-label="Historical revision restoration"
      aria-busy={busy}
    >
      {notice && (
        <div
          className={
            notice.tone === 'success'
              ? 'rr-notice rr-success'
              : 'rr-notice rr-error'
          }
          role={
            notice.tone === 'success'
              ? 'status'
              : 'alert'
          }
        >
          {notice.tone === 'success'
            ? <CheckCircle2 size={17} />
            : <AlertTriangle size={17} />}

          <span>
            {notice.message}
          </span>

          <button
            type="button"
            className="rr-dismiss"
            title="Dismiss restoration message"
            aria-label="Dismiss restoration message"
            onClick={() => setNotice(null)}
          >
            <X size={15} />
          </button>
        </div>
      )}

      {busy ? (
        <div
          className="rr-progress"
          role="status"
        >
          <RotateCcw size={16} />

          Restoring workspace source.
          The current working copy will be updated
          only after server confirmation.
        </div>
      ) : source !== null && (
        <>
          {confirming ? (
            <div className="rr-confirmation">
              <div className="rr-confirmation-heading">
                <AlertTriangle size={19} />

                <strong>
                  Restore revision #{
                    source.revision.revisionNumber
                  }?
                </strong>
              </div>

              <p>
                The saved files and folders from
                revision #{source.revision.revisionNumber}{' '}
                will replace the current workspace
                source.
              </p>

              <p>
                A new revision will be created if
                the source differs. All existing
                committed revisions will remain
                available.
              </p>
              <p>
  {runConfigurationsVerified
    ? (
        'Run configuration warnings are based on '
        + 'the most recently loaded server catalog.'
      )
    : (
        'The run configuration catalog is unavailable '
        + 'or outdated. Some affected configurations '
        + 'may not be listed below.'
      )}
  {' '}
  Configuration definitions will not be deleted
  during workspace restoration.
</p>

              {invalidConfigurations.length > 0 && (
                <div className="rr-configuration-warning">
                  <strong>
                    Run configuration warning
                  </strong>

                  <p>
                    The following configurations
                    reference Python scripts that
                    would be missing or invalid in
                    the restored workspace:
                  </p>

                  <ul>
                    {invalidConfigurations.map(
                      (configuration) => (
                        <li key={configuration.id}>
                          {configuration.name}
                        </li>
                      ),
                    )}
                  </ul>

                  <p>
                    These configurations will be
                    retained. Their targets may
                    need to be corrected before
                    execution.
                  </p>
                </div>
              )}

              <div className="rr-actions">
                <button
                  type="button"
                  className="rr-secondary"
                  onClick={cancelConfirmation}
                >
                  Cancel
                </button>

                <button
                  type="button"
                  className="rr-primary"
                  onClick={() => {
                    void confirmRestore()
                  }}
                >
                  <RotateCcw size={15} />

                  Confirm restoration
                </button>
              </div>
            </div>
          ) : (
            <div className="rr-toolbar">
              <div className="rr-description">
                <strong>
                  Restore historical source
                </strong>

                <small>
                  {eligible
                    ? (
                        `Restore revision #${source.revision.revisionNumber} `
                        + 'without deleting previous revisions.'
                      )
                    : unavailableReason()}
                </small>
              </div>

              <button
                type="button"
                className="rr-primary"
                disabled={!eligible}
                onClick={beginRestore}
                title={
                  eligible
                    ? 'Restore the selected historical revision'
                    : unavailableReason()
                }
              >
                <RotateCcw size={15} />

                Restore revision
              </button>
            </div>
          )}
        </>
      )}
    </section>
  )
}
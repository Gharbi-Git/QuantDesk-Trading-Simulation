import {
  useEffect,
  useId,
  useRef,
  useState,
} from 'react'

import {
  AlertTriangle,
  Database,
  FileCode2,
  Plus,
  RefreshCw,
  Save,
  Trash2,
  X,
} from 'lucide-react'

import {
  SERVER_EXECUTION_MODES,
  SERVER_RUN_CONFIGURATION_LIMIT,
} from '../../api/researchRunConfigurationCatalog'

import type {
  ServerExecutionMode,
  ServerRunConfigurationView,
} from '../../api/researchRunConfigurationCatalog'

import type {
  ServerRunConfigurationDraft,
  ServerRunConfigurationIdentity,
} from '../../api/researchRunConfigurationMutations'

import type {
  ServerRunConfigurations,
  ServerRunConfigurationMutationResult,
} from '../../hooks/useServerRunConfigurations'

import {
  validateExecutionParameters,
} from '../../types/executionParameters'

import {
  isRunnablePythonFile,
} from '../../types/runConfigurations'

import {
  getNodePath,
} from '../../types/workspace'

import type {
  WorkspaceNode,
} from '../../types/workspace'

import './run-configurations.css'
import './server-run-configurations.css'

// ============================================================
// 1. Component contracts
// ============================================================

type Props = {
  configurations: ServerRunConfigurations

  committedNodes: WorkspaceNode[]

  initialFileId?: string

  onDismiss: () => void
}

type EditorDraft = {
  identity: ServerRunConfigurationIdentity | null

  expectedRevisionId: string

  metadata: ServerRunConfigurationDraft

  parameterText: string

  replaceParameters: boolean
}

type Notice = {
  tone: 'success' | 'error' | 'info'
  message: string
}

const MODE_LABELS: Record<ServerExecutionMode, string> = {
  script: 'Script',
  research: 'Research',
  model: 'Model',
  backtest: 'Backtest',
  simulation: 'Simulation',
}

const MODE_DESCRIPTIONS: Record<ServerExecutionMode, string> = {
  script: 'Standalone Python script execution.',
  research: 'Quantitative research and exploratory analysis.',
  model: 'Pricing, estimation and predictive models.',
  backtest: 'Historical evaluation of trading strategies.',
  simulation: 'Monte Carlo and scenario analysis.',
}

// ============================================================
// 2. Presentation helpers
// ============================================================

function uniqueName(
  requested: string,

  items: ServerRunConfigurationView[],
): string {
  const base =
    requested.trim().slice(0, 80) || 'Python'

  const names = new Set(
    items.map(({ configuration }) =>
      configuration.name.toLowerCase(),
    ),
  )

  let name = base
  let index = 2

  while (names.has(name.toLowerCase())) {
    const suffix = ` ${index++}`

    name =
      base.slice(0, 80 - suffix.length)
      + suffix
  }

  return name
}

function entryPointLabel(
  item: ServerRunConfigurationView,
): string {
  switch (item.entryPoint.status) {
    case 'available':
      return item.entryPoint.path ?? 'Available'

    case 'missing':
      return 'Python script missing'

    case 'not-python-file':
      return 'Invalid Python entry point'

    case 'no-saved-workspace':
      return 'No committed workspace'
  }
}

function createNewDraft(
  items: ServerRunConfigurationView[],
  revisionId: string,
  fileId: string,
  fileName: string,
): EditorDraft {
  return {
    identity: null,

    expectedRevisionId: revisionId,

    metadata: {
      name: uniqueName(
        fileName.replace(/\.py$/i, ''),
        items,
      ),

      entryPointFileId: fileId,

      mode: 'script',

      environmentProfileId: null,

      resourceProfileId: null,
      workingDirectory: "",
    },

    parameterText: '{}',

    replaceParameters: true,
  }
}

function createEditDraft(
  item: ServerRunConfigurationView,
  revisionId: string,
): EditorDraft {
  const configuration = item.configuration

  return {
    identity: {
      id: configuration.id,
      version: configuration.version,
    },

    expectedRevisionId: revisionId,

    metadata: {
      name: configuration.name,

      entryPointFileId:
        configuration.entryPointFileId,

      mode: configuration.mode,

      environmentProfileId:
        configuration.environmentProfileId,

      resourceProfileId:
        configuration.resourceProfileId,
      workingDirectory: configuration.workingDirectory ?? "",
    },

    parameterText:
      JSON.stringify(
        configuration.parameters,
        null,
        2,
      ),

    // Preserve the original server document
    // unless replacement is explicitly enabled.

    replaceParameters: false,
  }
}

// ============================================================
// 3. Server configuration dialog
// ============================================================

export function ServerRunConfigurationsDialog({
  configurations,

  committedNodes,

  initialFileId,

  onDismiss,
}: Props) {
  const dialogRef =
    useRef<HTMLDialogElement | null>(null)

  const operationLock = useRef(false)

  const titleId = useId()

  const catalog = configurations.catalog

  const items = catalog?.items ?? []

  const revisionId =
    catalog?.currentRevisionId ?? null

  const files = committedNodes
    .filter(isRunnablePythonFile)
    .map((file) => ({
      id: file.id,

      name: file.name,

      path: getNodePath(
        committedNodes,
        file.id,
      ),
    }))
    .sort((first, second) =>
      first.path.localeCompare(second.path),
    )

  const directories = committedNodes.filter(node => node.kind === 'folder')
    .map(node => getNodePath(committedNodes, node.id)).sort()

  const [draft, setDraft] =
    useState<EditorDraft | null>(() => {
      const file = files.find(
        (item) => item.id === initialFileId,
      )

      if (
        file
        && revisionId !== null
        && configurations.canCreate
      ) {
        return createNewDraft(
          items,
          revisionId,
          file.id,
          file.name,
        )
      }

      return null
    })

  const [notice, setNotice] =
    useState<Notice | null>(null)

  const [operating, setOperating] =
    useState(false)

  const [confirmDelete, setConfirmDelete] =
    useState(false)

  const busy =
    operating || configurations.busy

  const editingItem =
    draft?.identity
      ? items.find(
          ({ configuration }) =>
            configuration.id
            === draft.identity?.id,
        )
      : undefined

  const staleDraft =
    draft !== null
    && (
      draft.expectedRevisionId !== revisionId
      || (
        draft.identity !== null
        && (
          !editingItem
          || editingItem.configuration.version
            !== draft.identity.version
        )
      )
    )

  const parameterError =
    draft?.replaceParameters
      ? validateExecutionParameters(
          draft.parameterText,
        )
      : null

  const validEntryPoint =
    draft !== null
    && (
      files.some(
        (file) =>
          file.id === draft.metadata.entryPointFileId,
      )
      || editingItem?.configuration.entryPointFileId
        === draft.metadata.entryPointFileId
    )

  const canSave =
    draft !== null
    && !busy
    && !staleDraft
    && !confirmDelete
    && configurations.canMutate
    && (
      draft.identity !== null
      || configurations.canCreate
    )
    && draft.metadata.name.trim().length > 0
    && validEntryPoint
    && parameterError === null

  // ==========================================================
  // 4. Native dialog lifecycle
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

  function dismiss(): void {
    if (
      operationLock.current
      || configurations.getSnapshot().status
        === 'mutating'
    ) {
      return
    }

    if (
      draft !== null
      && !window.confirm(
        'Discard the unsaved configuration draft?',
      )
    ) {
      return
    }

    onDismiss()
  }

  // ==========================================================
  // 5. Configuration draft operations
  // ==========================================================

  function beginCreate(): void {
    if (
      busy
      || draft !== null
      || !configurations.canCreate
      || revisionId === null
    ) {
      return
    }

    const file =
      files.find(
        (item) => item.id === initialFileId,
      ) ?? files[0]

    if (!file) {
      return
    }

    setNotice(null)
    setConfirmDelete(false)

    setDraft(
      createNewDraft(
        items,
        revisionId,
        file.id,
        file.name,
      ),
    )
  }

  function beginEdit(
    item: ServerRunConfigurationView,
  ): void {
    if (
      busy
      || draft !== null
      || revisionId === null
      || !configurations.canMutate
    ) {
      return
    }

    setNotice(null)
    setConfirmDelete(false)

    setDraft(
      createEditDraft(
        item,
        revisionId,
      ),
    )
  }

  function patchMetadata(
    patch: Partial<ServerRunConfigurationDraft>,
  ): void {
    setDraft((previous) =>
      previous
        ? {
            ...previous,

            metadata: {
              ...previous.metadata,
              ...patch,
            },
          }
        : previous,
    )

    setNotice(null)
  }

  function discardDraft(): void {
    if (operationLock.current) {
      return
    }

    setDraft(null)
    setConfirmDelete(false)
    setNotice(null)
  }

  async function refresh(): Promise<void> {
    if (busy || operationLock.current) {
      return
    }

    setNotice(null)

    const refreshed =
      await configurations.refresh()

    if (refreshed) {
      setNotice({
        tone: 'info',

        message:
          'Configuration catalog refreshed.',
      })
    }
  }

  // ==========================================================
  // 6. Mutation result handling
  // ==========================================================

  async function execute(
    operation: () =>
      Promise<ServerRunConfigurationMutationResult>,

    successMessage: string,
  ): Promise<void> {
    if (operationLock.current) {
      return
    }

    operationLock.current = true

    setOperating(true)
    setNotice(null)

    try {
      const result = await operation()

      switch (result.status) {
        case 'committed':
          setDraft(null)
          setConfirmDelete(false)

          setNotice({
            tone: result.refreshed
              ? 'success'
              : 'info',

            message:
              result.refreshed
                ? successMessage
                : (
                    successMessage
                    + ' Refresh the catalog before making further changes.'
                  ),
          })

          break

        case 'rejected':
          setConfirmDelete(false)

          setNotice({
            tone: 'error',

            message: result.error.message,
          })

          break

        case 'uncertain':
          // Do not allow a blind resubmission
          // of a potentially committed write.

          setDraft(null)
          setConfirmDelete(false)

          setNotice({
            tone: 'error',

            message:
              result.error.message
              + ' The write outcome is uncertain. '
              + 'Refresh and inspect the saved configurations before trying again.',
          })

          break
      }
    } catch (error) {
      setDraft(null)
      setConfirmDelete(false)

      setNotice({
        tone: 'error',

        message:
          (
            error instanceof Error
              ? error.message
              : 'The operation failed.'
          )
          + ' Refresh and inspect the catalog before retrying.',
      })
    } finally {
      operationLock.current = false

      setOperating(false)
    }
  }

  // ==========================================================
  // 7. Save and delete
  // ==========================================================

  async function save(): Promise<void> {
    if (
      !canSave
      || draft === null
      || operationLock.current
    ) {
      return
    }

    const request = {
      ...draft.metadata,

      expectedRevisionId:
        draft.expectedRevisionId,

      ...(draft.replaceParameters
        ? {
            parametersJson:
              draft.parameterText,
          }
        : {}),
    }

    if (draft.identity === null) {
      await execute(
        () => configurations.create(request),

        'Run configuration created.',
      )

      return
    }

    const identity = draft.identity

    await execute(
      () =>
        configurations.update(
          identity,
          {
            ...request,

            expectedVersion:
              identity.version,
          },
        ),

      'Run configuration updated.',
    )
  }

  async function remove(): Promise<void> {
    if (
      !confirmDelete
      || !draft?.identity
      || busy
      || staleDraft
      || !configurations.canMutate
    ) {
      return
    }

    const identity = draft.identity

    await execute(
      () => configurations.remove(identity),

      'Run configuration deleted.',
    )
  }

  // ==========================================================
  // 8. Dialog interface
  // ==========================================================

  return (
    <dialog
      ref={dialogRef}
      className="rs-run-config-dialog src-config-dialog"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault()
        dismiss()
      }}
    >
      <div className="rs-run-config-shell">

        <header className="rs-run-config-header">
          <div className="src-heading">
            <Database size={19} />

            <div>
              <h2 id={titleId}>
                Run Configurations
              </h2>

              <small>
                Server-backed configuration management
              </small>
            </div>
          </div>

          <button
            type="button"
            className="rs-icon-button"
            disabled={operating}
            aria-label="Close run configurations"
            onClick={dismiss}
          >
            <X size={18} />
          </button>
        </header>

        <div className="src-status">
          <span>
            {catalog
              ? `Committed workspace revision #${catalog.currentRevisionNumber}`
              : 'Configuration catalog unavailable'}
          </span>

          <span>
            {busy
              ? 'Working...'
              : configurations.requiresRefresh
                ? 'Refresh required'
                : 'Server storage'}
          </span>
        </div>

        {notice && (
          <div
            className={`src-notice src-${notice.tone}`}
            role={
              notice.tone === 'error'
                ? 'alert'
                : 'status'
            }
          >
            {notice.message}
          </div>
        )}

        {configurations.error && (
          <div
            className="src-notice src-error"
            role="alert"
          >
            {configurations.error.message}
          </div>
        )}

        {!configurations.matchesWorkspace
          && catalog !== null && (
            <div
              className="src-notice src-error"
              role="alert"
            >
              Configuration availability is not synchronized
              with the active committed workspace.
              Reload or reconcile the workspace if necessary.
            </div>
          )}

        <div className="rs-run-config-body">

          {/* Persisted configuration catalog */}

          <aside className="rs-run-config-sidebar">
            <div className="rs-run-config-actions">
              <button
                type="button"
                className="rs-icon-button"
                title="New configuration"
                aria-label="New configuration"
                disabled={
                  busy
                  || draft !== null
                  || !configurations.canCreate
                  || files.length === 0
                }
                onClick={beginCreate}
              >
                <Plus size={17} />
              </button>

              <button
                type="button"
                className="rs-icon-button"
                title="Refresh configuration catalog"
                aria-label="Refresh configuration catalog"
                disabled={busy}
                onClick={() => {
                  void refresh()
                }}
              >
                <RefreshCw size={15} />
              </button>
            </div>

            <div className="rs-run-config-category">
              Persisted configurations
            </div>

            <div className="rs-run-config-list src-list">
              {items.map((item) => {
                const configuration =
                  item.configuration

                const selected =
                  draft?.identity?.id
                  === configuration.id

                const active =
                  configurations.activeConfigurationId
                  === configuration.id

                return (
                  <button
                    key={configuration.id}
                    type="button"
                    className="rs-run-config-item src-item"
                    aria-pressed={selected}
                    disabled={
                      busy
                      || draft !== null
                      || !configurations.canMutate
                      || revisionId === null
                    }
                    onClick={() => {
                      beginEdit(item)
                    }}
                  >
                    <FileCode2 size={17} />

                    <div className="src-item-content">
                      <strong>
                        {configuration.name}
                      </strong>

                      <small>
                        {MODE_LABELS[configuration.mode]}

                        {active ? ' · Active' : ''}
                      </small>

                      <small
                        className={
                          item.entryPoint.isAvailable
                            ? ''
                            : 'src-invalid'
                        }
                        title={entryPointLabel(item)}
                      >
                        {entryPointLabel(item)}
                      </small>
                    </div>
                  </button>
                )
              })}

              {items.length === 0 && !busy && (
                <p className="src-empty-list">
                  No persisted run configurations.
                </p>
              )}
            </div>

            <small className="rs-run-config-count">
              {items.length}
              {' / '}
              {SERVER_RUN_CONFIGURATION_LIMIT}
              {' configurations'}
            </small>
          </aside>

          {/* Configuration editor */}

          <main className="rs-run-config-form">
            {draft ? (
              <form
                className="src-editor-form"
                onSubmit={(event) => {
                  event.preventDefault()

                  void save()
                }}
              >
                <h3>
                  {draft.identity
                    ? 'Edit configuration'
                    : 'New configuration'}
                </h3>

                <small>
                  Workspace revision bound to this draft.

                  {draft.identity
                    ? ` Configuration version ${draft.identity.version}.`
                    : ' New configuration.'}
                </small>

                {staleDraft && (
                  <div
                    className="src-warning"
                    role="alert"
                  >
                    <AlertTriangle size={17} />

                    <span>
                      The workspace or configuration changed.
                      Discard this draft and reopen the latest version.
                    </span>
                  </div>
                )}

                <fieldset
                  className="src-fields"
                  disabled={
                    busy
                    || staleDraft
                    || confirmDelete
                  }
                >
                  <label>
                    Configuration name

                    <input
                      value={draft.metadata.name}
                      maxLength={80}
                      required
                      onChange={(event) => {
                        patchMetadata({
                          name: event.target.value,
                        })
                      }}
                    />
                  </label>

                  <label>
                    Committed Python entry point

                    <select
                      value={
                        draft.metadata.entryPointFileId
                      }
                      onChange={(event) => {
                        patchMetadata({
                          entryPointFileId:
                            event.target.value,
                        })
                      }}
                    >
                      {!files.some(
                        (file) =>
                          file.id === draft.metadata.entryPointFileId,
                      ) && (
                        <option
                          value={
                            draft.metadata.entryPointFileId
                          }
                        >
                          Missing or invalid Python script
                        </option>
                      )}

                      {files.map((file) => (
                        <option
                          key={file.id}
                          value={file.id}
                        >
                          {file.path}
                        </option>
                      ))}
                    </select>

                    <small>
                      References follow stable file IDs.
                      Save new Python files before selecting them.
                    </small>
                  </label>

                  <label>
                    Working directory
                    <select value={draft.metadata.workingDirectory ?? ""}
                      onChange={event => patchMetadata({workingDirectory: event.target.value})}>
                      <option value="">Project root</option>
                      {draft.metadata.workingDirectory && !directories.includes(draft.metadata.workingDirectory) &&
                        <option value={draft.metadata.workingDirectory}>Missing: {draft.metadata.workingDirectory}</option>}
                      {directories.map(path => <option key={path} value={path}>{path}</option>)}
                    </select>
                    <small>Relative Python reads and writes start here. Successful native runs save files back to the project.</small>
                  </label>

                  <label>
                    Execution mode

                    <select
                      value={draft.metadata.mode}
                      onChange={(event) => {
                        patchMetadata({
                          mode:
                            event.target.value as ServerExecutionMode,
                        })
                      }}
                    >
                      {SERVER_EXECUTION_MODES.map((mode) => (
                        <option
                          key={mode}
                          value={mode}
                        >
                          {MODE_LABELS[mode]}
                        </option>
                      ))}
                    </select>

                    <small>
                      {
                        MODE_DESCRIPTIONS[
                          draft.metadata.mode
                        ]
                      }
                    </small>
                  </label>

                  <div className="src-profile-grid">
                    <label>
                      Environment profile

                      <input
                        readOnly
                        value={
                          draft.metadata.environmentProfileId
                          ?? 'Default'
                        }
                      />
                    </label>

                    <label>
                      Resource profile

                      <input
                        readOnly
                        value={
                          draft.metadata.resourceProfileId
                          ?? 'Default'
                        }
                      />
                    </label>
                  </div>

                  <small>
                    Approved profile selection will be
                    connected to the execution infrastructure.
                    Existing profile identifiers are preserved.
                  </small>

                  <h3>Execution parameters</h3>

                  {draft.identity !== null && (
                    <label className="src-parameter-toggle">
                      <input
                        type="checkbox"
                        checked={draft.replaceParameters}
                        onChange={(event) => {
                          const replace =
                            event.target.checked

                          setDraft((previous) =>
                            previous
                              ? {
                                  ...previous,

                                  replaceParameters:
                                    replace,
                                }
                              : previous,
                          )
                        }}
                      />

                      Replace the complete parameter document
                    </label>
                  )}

                  <label>
                    JSON parameter document

                    <textarea
                      className="src-json"
                      value={draft.parameterText}
                      readOnly={
                        !draft.replaceParameters
                      }
                      spellCheck={false}
                      autoComplete="off"
                      onChange={(event) => {
                        const text = event.target.value

                        setDraft((previous) =>
                          previous
                            ? {
                                ...previous,

                                parameterText: text,
                              }
                            : previous,
                        )
                      }}
                      aria-invalid={
                        parameterError !== null
                      }
                    />

                    <small>
                      {draft.replaceParameters
                        ? (
                            'The complete document will be replaced. '
                            + 'Use strings for numbers requiring exact '
                            + 'precision or representation.'
                          )
                        : (
                            'Decoded display only. The original '
                            + 'server parameter document will be preserved.'
                          )}
                    </small>
                  </label>

                  {parameterError && (
                    <p
                      className="src-invalid"
                      role="alert"
                    >
                      {parameterError}
                    </p>
                  )}

                  {!parameterError
                    && draft.replaceParameters && (
                      <small className="src-success">
                        Parameter document passed local validation.
                      </small>
                    )}
                </fieldset>

                {draft.identity && (
                  <div className="src-delete-area">
                    {confirmDelete ? (
                      <>
                        <p>
                          Delete this persisted configuration?
                          Its Python source and workspace
                          revision history will remain unchanged.
                        </p>

                        <button
                          type="button"
                          className="src-danger-button"
                          disabled={
                            busy
                            || staleDraft
                            || !configurations.canMutate
                          }
                          onClick={() => {
                            void remove()
                          }}
                        >
                          Confirm deletion
                        </button>

                        <button
                          type="button"
                          className="rs-run-config-secondary"
                          disabled={busy}
                          onClick={() => {
                            setConfirmDelete(false)
                          }}
                        >
                          Cancel deletion
                        </button>
                      </>
                    ) : (
                      <button
                        type="button"
                        className="src-danger-button"
                        disabled={
                          busy
                          || staleDraft
                          || !configurations.canMutate
                        }
                        onClick={() => {
                          setConfirmDelete(true)
                        }}
                      >
                        <Trash2 size={14} />

                        Delete configuration
                      </button>
                    )}
                  </div>
                )}

                <div className="src-form-actions">
                  <button
                    type="button"
                    className="rs-run-config-secondary"
                    disabled={operating}
                    onClick={discardDraft}
                  >
                    Discard draft
                  </button>

                  <button
                    type="submit"
                    className="rs-run-config-primary"
                    disabled={!canSave}
                  >
                    <Save size={15} />

                    {operating
                      ? 'Saving...'
                      : 'Save configuration'}
                  </button>
                </div>
              </form>
            ) : (
              <div className="rs-run-config-empty">
                <FileCode2 size={36} />

                <strong>
                  {busy
                    ? 'Loading configurations...'
                    : 'Select or create a configuration'}
                </strong>

                <p>
                  {files.length === 0
                    ? 'Save a Python script before creating a configuration.'
                    : 'Configure committed Python scripts for research and execution.'}
                </p>

                {initialFileId
                  && !files.some(
                    (file) => file.id === initialFileId,
                  ) && (
                    <small>
                      The requested file is not present
                      in the committed workspace.
                    </small>
                  )}

                <button
                  type="button"
                  className="rs-run-config-primary"
                  disabled={
                    busy
                    || !configurations.canCreate
                    || files.length === 0
                  }
                  onClick={beginCreate}
                >
                  <Plus size={15} />

                  New configuration
                </button>
              </div>
            )}
          </main>
        </div>

        <footer className="rs-run-config-footer">
          <small>
            Configurations are persisted independently.
            Actual Python execution is not yet connected.
          </small>

          <button
            type="button"
            className="rs-run-config-secondary"
            disabled={operating}
            onClick={dismiss}
          >
            Close
          </button>
        </footer>
      </div>
    </dialog>
  )
}
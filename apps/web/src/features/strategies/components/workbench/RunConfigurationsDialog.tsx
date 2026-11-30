import {
  useEffect,
  useId,
  useRef,
  useState,
} from 'react'

import {
  Copy,
  FileCode2,
  Minus,
  Plus,
  X,
} from 'lucide-react'

import { getNodePath } from '../../types/workspace'

import type {
  WorkspaceNode,
} from '../../types/workspace'

import {
  configurationPath,
  isRunnablePythonFile,
  MAX_RUN_CONFIGURATIONS,
  newRunConfiguration,
  validateRunSettings,
} from '../../types/runConfigurations'

import type {
  ProjectExecutionSettings,
  RunConfiguration,
} from '../../types/runConfigurations'

import './run-configurations.css'

type Props = {
  settings: ProjectExecutionSettings
  nodes: WorkspaceNode[]
  initialFileId?: string
  onSave: (settings: ProjectExecutionSettings) => string | null
  onDismiss: () => void
}

export function RunConfigurationsDialog({
  settings,
  nodes,
  initialFileId,
  onSave,
  onDismiss,
}: Props) {
  const dialog = useRef<HTMLDialogElement>(null)
  const titleId = useId()

  const files = nodes
    .filter(isRunnablePythonFile)
    .map((file) => ({
      id: file.id,
      name: file.name,
      path: getNodePath(nodes, file.id),
    }))
    .sort((a, b) => a.path.localeCompare(b.path))

  const [initial] = useState(() => {
    const configurations =
      settings.configurations.map(
        (config) => ({ ...config }),
      )

    let selectedId =
      settings.activeConfigurationId ??
      configurations[0]?.id ??
      null

    const file = files.find(
      (item) => item.id === initialFileId,
    )

    if (
      file &&
      configurations.length < MAX_RUN_CONFIGURATIONS
    ) {
      const config = newRunConfiguration(
        configurations,
        file.id,
        file.name.replace(/\.py$/i, ''),
      )

      configurations.push(config)
      selectedId = config.id
    }

    return { configurations, selectedId }
  })

  const [draft, setDraft] =
    useState(initial.configurations)

  const [selectedId, setSelectedId] =
    useState<string | null>(initial.selectedId)

  const [error, setError] = useState(
    initialFileId &&
    settings.configurations.length >= MAX_RUN_CONFIGURATIONS
      ? 'Configuration limit reached.'
      : '',
  )

  const selected = draft.find(
    (config) => config.id === selectedId,
  )

  const atLimit =
    draft.length >= MAX_RUN_CONFIGURATIONS

  useEffect(() => {
    const element = dialog.current

    if (!element) return

    element.showModal()

    return () => {
      if (element.open) {
        element.close()
      }
    }
  }, [])

  function updateSelected(
    patch: Partial<RunConfiguration>,
  ) {
    setDraft(
      (current) =>
        current.map(
          (config) =>
            config.id === selectedId
              ? { ...config, ...patch }
              : config,
        ),
    )

    setError('')
  }

  function addConfiguration() {
    const file = files[0]

    if (!file || atLimit) return

    const config = newRunConfiguration(
      draft,
      file.id,
      file.name.replace(/\.py$/i, ''),
    )

    setDraft([...draft, config])
    setSelectedId(config.id)
    setError('')
  }

  function duplicateConfiguration() {
    if (!selected || atLimit) return

    const config = newRunConfiguration(
      draft,
      selected.entryPointFileId,
      selected.name.slice(0, 75) + ' copy',
    )

    setDraft([...draft, config])
    setSelectedId(config.id)
    setError('')
  }

  function removeConfiguration() {
    if (!selected) return

    const next = draft.filter(
      (config) => config.id !== selected.id,
    )

    setDraft(next)
    setSelectedId(next[0]?.id ?? null)
    setError('')
  }

  function applyConfiguration() {
    const next: ProjectExecutionSettings = {
      activeConfigurationId: selectedId,
      configurations: draft.map(
        (config) => ({
          ...config,
          name: config.name.trim(),
        }),
      ),
    }

    const validation = validateRunSettings(
      next,
      nodes,
      settings,
    )

    if (validation) {
      setError(validation)
      return
    }

    const saveError = onSave(next)

    if (saveError) {
      setError(saveError)
      return
    }

    onDismiss()
  }

  return (
    <dialog
      ref={dialog}
      className="rs-run-config-dialog"
      aria-labelledby={titleId}
      onCancel={(event) => {
        event.preventDefault()
        onDismiss()
      }}
    >
      <form
        className="rs-run-config-shell"
        onSubmit={(event) => {
          event.preventDefault()
          applyConfiguration()
        }}
      >
        <header className="rs-run-config-header">
          <h2 id={titleId}>
            Run Configurations
          </h2>

          <button
            type="button"
            className="rs-icon-button"
            aria-label="Close Run Configurations"
            onClick={onDismiss}
          >
            <X size={18} />
          </button>
        </header>

        <div className="rs-run-config-body">

          <aside className="rs-run-config-sidebar">

            <div className="rs-run-config-actions">

              <button
                type="button"
                className="rs-icon-button"
                title="Add Python configuration"
                aria-label="Add configuration"
                disabled={!files.length || atLimit}
                onClick={addConfiguration}
              >
                <Plus size={16} />
              </button>

              <button
                type="button"
                className="rs-icon-button"
                title="Remove configuration"
                aria-label="Remove configuration"
                disabled={!selected}
                onClick={removeConfiguration}
              >
                <Minus size={16} />
              </button>

              <button
                type="button"
                className="rs-icon-button"
                title="Duplicate configuration"
                aria-label="Duplicate configuration"
                disabled={!selected || atLimit}
                onClick={duplicateConfiguration}
              >
                <Copy size={15} />
              </button>

            </div>

            <div className="rs-run-config-category">
              Python
            </div>

            <div
              className="rs-run-config-list"
              aria-label="Saved run configurations"
            >
              {draft.map((config) => {
                const valid =
                  configurationPath(config, nodes) !== null

                return (
                  <button
                    key={config.id}
                    type="button"
                    aria-pressed={config.id === selectedId}
                    className="rs-run-config-item"
                    onClick={() => {
                      setSelectedId(config.id)
                      setError('')
                    }}
                  >
                    <FileCode2
                      size={15}
                      aria-hidden="true"
                    />

                    <span>
                      {config.name || 'Unnamed configuration'}
                    </span>

                    {!valid && (
                      <small className="rs-run-config-invalid">
                        Invalid
                      </small>
                    )}
                  </button>
                )
              })}
            </div>

            <small className="rs-run-config-count">
              {draft.length} / {MAX_RUN_CONFIGURATIONS}
            </small>

          </aside>

          <main className="rs-run-config-form">

            {selected ? (
              <>
                <label>
                  Name

                  <input
                    value={selected.name}
                    maxLength={80}
                    onChange={(event) =>
                      updateSelected({
                        name: event.target.value,
                      })
                    }
                  />
                </label>

                <h3>
                  Execution settings
                </h3>

                <label>
                  Script path

                  <select
                    value={selected.entryPointFileId}
                    onChange={(event) =>
                      updateSelected({
                        entryPointFileId: event.target.value,
                      })
                    }
                  >
                    {!files.some(
                      (file) =>
                        file.id === selected.entryPointFileId,
                    ) && (
                      <option value={selected.entryPointFileId}>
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
                    References follow file renames and moves.
                  </small>
                </label>

                <label>
                  Python environment

                  <input
                    readOnly
                    value="Managed Python environment"
                  />

                  <small>
                    Environment service not connected.
                  </small>
                </label>

                <label>
                  Working directory

                  <input
                    readOnly
                    value="Project root"
                  />
                </label>

                <label>
                  Dependency manifest

                  <input
                    readOnly
                    value="requirements.txt"
                  />

                  <small>
                    Requested dependencies are managed
                    through Library Manager.
                  </small>
                </label>

                <p className="rs-run-config-help">
                  Execution parameters, datasets and resource
                  profiles will become available when the
                  execution contract and runtime are connected.
                </p>

              </>
            ) : (
              <div className="rs-run-config-empty">
                <FileCode2 size={32} />

                <strong>
                  No configuration selected
                </strong>

                <p>
                  {files.length
                    ? 'Use the + button to create a Python run configuration.'
                    : 'Create a Python file in Explorer first.'}
                </p>
              </div>
            )}

          </main>

        </div>

        {error && (
          <p
            className="rs-run-config-error"
            role="alert"
          >
            {error}
          </p>
        )}

        <footer className="rs-run-config-footer">

          <small>
            Configurations are stored in project metadata.
            Source files are saved separately.
          </small>

          <button
            type="button"
            className="rs-run-config-secondary"
            onClick={onDismiss}
          >
            Cancel
          </button>

          <button
            type="submit"
            className="rs-run-config-primary"
          >
            OK
          </button>

        </footer>

      </form>
    </dialog>
  )
}

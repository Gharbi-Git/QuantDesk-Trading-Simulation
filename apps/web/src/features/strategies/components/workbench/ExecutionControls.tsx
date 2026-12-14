
import {
  Play,
  Settings2,
  Square,
} from 'lucide-react'

import type {
  ExecutionAction,
} from '../../types/executionActions'

import type {
  ProjectExecutionSettings,
} from '../../types/runConfigurations'

import './execution-controls.css'
import './run-configurations.css'

type Props = {
  activePythonFileId: string | null

  settings: ProjectExecutionSettings

  configurationSelectionDisabled?: boolean

  configurationEditorDisabled?: boolean

  executionBlockedReason?: string | null

  serverExecution?: boolean

  unavailableConfigurationIds?:
    ReadonlySet<string>

  onSelectConfiguration:
    (id: string | null) => void

  onEditConfigurations: () => void

  onAction:
    (action: ExecutionAction) => void
}

export function ExecutionControls({
  activePythonFileId,

  settings,

  configurationSelectionDisabled = false,

  configurationEditorDisabled = false,

  executionBlockedReason = null,

  serverExecution = false,

  unavailableConfigurationIds,

  onSelectConfiguration,

  onEditConfigurations,

  onAction,
}: Props) {
  const currentFileMode =
    settings.activeConfigurationId === null

  const disabledReason =
    executionBlockedReason
    ?? (
      currentFileMode
      && !activePythonFileId
        ? 'Open a Python file first'
        : null
    )

  const disabled =
    disabledReason !== null

  function run() {
    if (disabled) {
      return
    }

    onAction(
      currentFileMode
        ? {
            kind: 'run-file',

            fileId: activePythonFileId,
          }
        : {
            kind: 'run-project',
          },
    )
  }

  return (
    <div className="rs-execution-controls">
      <select
        className="rs-configuration-selector"
        aria-label="Active run configuration"
        title="Select run configuration"
        value={
          settings.activeConfigurationId ?? ''
        }
        disabled={
          configurationSelectionDisabled
        }
        onChange={(event) =>
          onSelectConfiguration(
            event.target.value || null,
          )
        }
      >
        <option value="">
          Current File
        </option>

        {settings.configurations.map(
          (config) => (
            <option
              key={config.id}
              value={config.id}
            >
              {config.name}

              {unavailableConfigurationIds?.has(
                config.id,
              )
                ? ' (Unavailable)'
                : ''}
            </option>
          ),
        )}
      </select>

      <button
        type="button"
        className="rs-icon-button rs-configuration-run"
        title={
          disabledReason
          ?? 'Submit selected committed Python target'
        }
        aria-label="Run selected target"
        disabled={disabled}
        onClick={run}
      >
        <Play size={16} />
      </button>

      <button
        type="button"
        className="rs-icon-button"
        title="Execution cancellation is not yet available"
        aria-label="Stop execution"
        disabled
      >
        <Square size={14} />
      </button>

      <button
        type="button"
        className="rs-icon-button"
        title="Edit Configurations..."
        aria-label="Edit Run Configurations"
        disabled={
          configurationEditorDisabled
        }
        onClick={
          onEditConfigurations
        }
      >
        <Settings2 size={16} />
      </button>

      <span
        className="rs-execution-unavailable"
        title={
          serverExecution
            ? 'SCRIPT submission through the authenticated execution API'
            : 'Execution requires a server-backed project'
        }
      >
        {serverExecution
          ? 'SCRIPT execution'
          : 'Server project required'}
      </span>
    </div>
  )
}

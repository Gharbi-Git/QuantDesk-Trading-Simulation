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

  executionBlockedReason: string | null

  serverExecution: boolean

  unavailableConfigurationIds?: ReadonlySet<string>

  cancellationBlockedReason: string | null

  retryCancellation?: boolean

  onSelectConfiguration: (id: string | null) => void

  onEditConfigurations: () => void

  onAction: (action: ExecutionAction) => void
}

export function ExecutionControls({
  activePythonFileId,

  settings,

  configurationSelectionDisabled = false,

  configurationEditorDisabled = false,

  executionBlockedReason,

  serverExecution,

  unavailableConfigurationIds,

  cancellationBlockedReason,

  retryCancellation = false,

  onSelectConfiguration,

  onEditConfigurations,

  onAction,
}: Props) {
  const currentFileMode =
    settings.activeConfigurationId === null

  const disabledReason =
    !serverExecution
      ? 'Execution requires a server-backed project'
      : (
          executionBlockedReason ??
          (
            currentFileMode && !activePythonFileId
              ? 'Open a Python file first'
              : null
          )
        )

  const runDisabled =
    disabledReason !== null

  const stopDisabledReason =
    !serverExecution
      ? 'Execution requires a server-backed project'
      : cancellationBlockedReason

  const stopDisabled =
    stopDisabledReason !== null

  const stopLabel =
    retryCancellation
      ? 'Retry execution cancellation'
      : 'Stop execution'

  function run() {
    if (runDisabled) {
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

  function stop() {
    if (stopDisabled) {
      return
    }

    onAction({
      kind: 'stop',
    })
  }

  return (
    <div className="rs-execution-controls">
      <select
        className="rs-configuration-selector"
        aria-label="Active run configuration"
        title="Select run configuration"
        value={settings.activeConfigurationId ?? ''}
        disabled={configurationSelectionDisabled}
        onChange={(event) =>
          onSelectConfiguration(
            event.target.value || null,
          )
        }
      >
        <option value="">
          Current File
        </option>

        {settings.configurations.map((config) => (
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
        ))}
      </select>

      <button
        type="button"
        className="rs-icon-button rs-configuration-run"
        title={
          disabledReason ??
          'Run selected committed Python target'
        }
        aria-label="Run selected target"
        disabled={runDisabled}
        onClick={run}
      >
        <Play size={16} /> <span>Run</span>
      </button>

      <button
        type="button"
        className="rs-icon-button"
        title={
          stopDisabledReason ??
          (
            retryCancellation
              ? 'Retry cancellation for the same execution'
              : 'Request cancellation of the active execution'
          )
        }
        aria-label={stopLabel}
        disabled={stopDisabled}
        onClick={stop}
      >
        <Square size={14} /> <span>Stop</span>
      </button>

      <button
        type="button"
        className="rs-icon-button"
        title="Edit Configurations..."
        aria-label="Edit Run Configurations"
        disabled={configurationEditorDisabled}
        onClick={onEditConfigurations}
      >
        <Settings2 size={16} />
      </button>

      <span className="rs-execution-unavailable">
        {serverExecution
          ? 'SCRIPT execution'
          : 'Server project required'}
      </span>
    </div>
  )
}
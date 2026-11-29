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

import {
  unavailableEnvironment,
} from '../../types/libraryManager'

import './execution-controls.css'
import './run-configurations.css'

type Props = {
  activePythonFileId: string | null
  settings: ProjectExecutionSettings

  onSelectConfiguration: (id: string | null) => void
  onEditConfigurations: () => void
  onAction: (action: ExecutionAction) => void
}

export function ExecutionControls({
  activePythonFileId,
  settings,
  onSelectConfiguration,
  onEditConfigurations,
  onAction,
}: Props) {
  const currentFileMode =
    settings.activeConfigurationId === null

  const disabled =
    currentFileMode && !activePythonFileId

  function run() {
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
        value={settings.activeConfigurationId ?? ''}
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
          </option>
        ))}
      </select>

      <button
        type="button"
        className="rs-icon-button rs-configuration-run"
        title={
          disabled
            ? 'Open a Python file first'
            : 'Run selected target - runtime unavailable'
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
        title="Stop - no active execution"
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
        onClick={onEditConfigurations}
      >
        <Settings2 size={16} />
      </button>

      <span className="rs-execution-unavailable">
        {unavailableEnvironment.label}
      </span>

    </div>
  )
}

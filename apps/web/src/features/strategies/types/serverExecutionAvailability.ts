import {
  findServerRunConfiguration,
  matchesRunConfigurationWorkspace,
} from '../api/researchRunConfigurationCatalog'

import type {
  ServerRunConfigurationState,
} from '../hooks/useServerRunConfigurations'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import {
  isRunnablePythonFile,
} from './runConfigurations'

export function configuredExecutionBlockReason(
  state: ServerRunConfigurationState,
  workspace: ServerWorkspaceState,
): string | null {
  if (
    workspace.status !== 'ready'
    || workspace.requiresReload
    || workspace.baseline === null
  ) {
    return 'The server workspace must be ready before execution.'
  }

  if (
    state.status !== 'ready'
    || state.requiresRefresh
    || state.catalog === null
  ) {
    return 'Refresh the run configuration catalog before execution.'
  }

  const baseline = workspace.baseline

  if (
    !matchesRunConfigurationWorkspace(
      state.catalog,
      {
        projectId: baseline.project.id,
        currentRevisionId: baseline.revision?.id ?? null,
        currentRevisionNumber:
          baseline.revision?.revisionNumber ?? 0,
      },
    )
  ) {
    return 'Run configurations refer to a different workspace revision.'
  }

  if (baseline.revision === null) {
    return 'Save the workspace before configured execution.'
  }

  if (state.activeConfigurationId === null) {
    return 'Select a persisted run configuration first.'
  }

  const selected = findServerRunConfiguration(
    state.catalog,
    state.activeConfigurationId,
  )

  if (!selected) {
    return 'The selected run configuration no longer exists.'
  }

  if (!selected.entryPoint.isAvailable) {
    return (
      'Python entry point missing or invalid for configuration: '
      + selected.configuration.name
    )
  }

  if (
    !isRunnablePythonFile(
      baseline.nodes.find(
        (node) =>
          node.id === selected.configuration.entryPointFileId,
      ),
    )
  ) {
    return 'The configured Python entry point is not present in the committed workspace.'
  }

  if (workspace.dirty) {
    return 'Save your workspace changes before configured execution.'
  }

  return null
}
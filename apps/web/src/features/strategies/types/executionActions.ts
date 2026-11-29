import { getNodePath } from './workspace'

import type {
  WorkspaceNode,
} from './workspace'

import {
  isRunnablePythonFile,
  resolveRunConfiguration,
} from './runConfigurations'

import type {
  ProjectExecutionSettings,
} from './runConfigurations'

export { isRunnablePythonFile } from './runConfigurations'

export type ExecutionAction =
  | {
      kind: 'run-file'
      fileId: string | null
    }
  | { kind: 'run-project' }
  | { kind: 'stop' }

// UI-only execution intent.
// No jobs are submitted in this phase.

export function describeExecutionAction(
  action: ExecutionAction,
  nodes: WorkspaceNode[],
  settings: ProjectExecutionSettings,
): string {
  if (action.kind === 'stop') {
    return 'No active execution to stop. Runtime not connected.'
  }

  if (action.kind === 'run-project') {
    const target = resolveRunConfiguration(
      settings,
      nodes,
    )

    if (!target.ok) {
      return 'Execution not submitted: ' +
        target.reason
    }

    return (
      'Execution not submitted: ' +
      getNodePath(nodes, target.file.id) +
      ' (Configuration: ' +
      target.configuration.name +
      '). Python runtime is not connected.'
    )
  }

  const file = nodes.find(
    (node) => node.id === action.fileId,
  )

  if (!isRunnablePythonFile(file)) {
    return 'Execution not submitted: Select a Python file to run.'
  }

  return (
    'Execution not submitted: ' +
    getNodePath(nodes, file.id) +
    '. Python runtime is not connected.'
  )
}


import {
  createScriptExecutionSubmission,
  isExecutionIdentifier,
} from '../api/researchExecutionContracts'

import {
  areWorkspaceNodesEqual,
  validateWorkspaceRevision,
} from '../api/researchWorkspaceAdapter'

import {
  findServerRunConfiguration,
  matchesRunConfigurationWorkspace,
} from '../api/researchRunConfigurationCatalog'

import {
  getNodePath,
  isValidWorkspace,
} from './workspace'

import {
  isRunnablePythonFile,
} from './runConfigurations'

import type {
  ScriptExecutionSubmission,
} from '../api/researchExecutionContracts'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerRunConfigurationState,
} from '../hooks/useServerRunConfigurations'

import type {
  ExecutionAction,
} from './executionActions'

// ============================================================
// 1. Public execution target contracts
// ============================================================

export type ExecutionTargetBlockCode =
  | 'UNSUPPORTED_ACTION'
  | 'SERVER_PROJECT_REQUIRED'
  | 'INVALID_PROJECT_ID'
  | 'WORKSPACE_UNAVAILABLE'
  | 'WORKSPACE_NOT_READY'
  | 'WORKSPACE_RECONCILIATION_REQUIRED'
  | 'WORKSPACE_PROJECT_MISMATCH'
  | 'COMMITTED_REVISION_REQUIRED'
  | 'INVALID_COMMITTED_REVISION'
  | 'WORKSPACE_REVISION_MISMATCH'
  | 'UNSAVED_WORKSPACE'
  | 'INVALID_COMMITTED_WORKSPACE'
  | 'PYTHON_FILE_REQUIRED'
  | 'INVALID_ENTRY_POINT'
  | 'CONFIGURATION_CATALOG_UNAVAILABLE'
  | 'CONFIGURATION_CATALOG_NOT_READY'
  | 'CONFIGURATION_REVISION_MISMATCH'
  | 'CONFIGURATION_REQUIRED'
  | 'CONFIGURATION_NOT_FOUND'
  | 'CONFIGURATION_PROJECT_MISMATCH'
  | 'CONFIGURATION_ENTRY_POINT_UNAVAILABLE'
  | 'CONFIGURATION_PATH_MISMATCH'
  | 'UNSUPPORTED_EXECUTION_MODE'
  | 'UNSUPPORTED_PARAMETER_BINDING'
  | 'INVALID_ENVIRONMENT_PROFILE'
  | 'UNSUPPORTED_RESOURCE_PROFILE'

export interface ExecutionTargetBlock {
  ok: false
  code: ExecutionTargetBlockCode
  reason: string
}

export interface CommittedExecutionTarget {
  kind: 'run-file' | 'run-project'

  projectId: string

  revisionId: string

  revisionNumber: number

  archiveDigest: string

  entryPointFileId: string

  entryPointPath: string

  configurationId: string | null

  configurationVersion: number | null

  configurationName: string | null

  submission: ScriptExecutionSubmission
}

export type ExecutionTargetResolution =
  | {
      ok: true
      target: CommittedExecutionTarget
    }
  | ExecutionTargetBlock

export interface ResolveExecutionTargetInput {
  storage: 'local' | 'server'

  projectId: string

  action: ExecutionAction

  workspace:
    | ServerWorkspaceState
    | null
    | undefined

  configurations?:
    | ServerRunConfigurationState
    | null
}

// ============================================================
// 2. Internal validation helpers
// ============================================================

const GUID_PATTERN =
  /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

function isGuid(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length === 36
    && GUID_PATTERN.test(value)
    && value !== EMPTY_GUID
  )
}

function sameId(
  left: string | null | undefined,
  right: string | null | undefined,
): boolean {
  return (
    typeof left === 'string'
    && typeof right === 'string'
    && left.toLowerCase()
      === right.toLowerCase()
  )
}

function blocked(
  code: ExecutionTargetBlockCode,
  reason: string,
): ExecutionTargetBlock {
  return {
    ok: false,
    code,
    reason,
  }
}

// ============================================================
// 3. Resolve an immutable server execution target
// ============================================================

/**
 * Resolve execution exclusively from the committed
 * server workspace baseline.
 *
 * This function:
 *
 * - Does not modify the editor.
 * - Does not save the workspace.
 * - Does not create a revision.
 * - Does not submit an execution.
 * - Does not use local project persistence.
 * - Does not silently downgrade unsupported modes.
 *
 * The backend retains authority over the current
 * project head, archive integrity, environment
 * approval and final execution admission.
 */
export function resolveServerExecutionTarget(
  input: ResolveExecutionTargetInput,
): ExecutionTargetResolution {
  const {
    storage,
    projectId,
    action,
    workspace,
    configurations,
  } = input

  // ----------------------------------------------------------
  // 4. Validate execution intent
  // ----------------------------------------------------------

  if (action.kind === 'stop') {
    return blocked(
      'UNSUPPORTED_ACTION',
      'Stopping an execution requires an execution identity.',
    )
  }

  if (storage !== 'server') {
    return blocked(
      'SERVER_PROJECT_REQUIRED',
      'Execution requires a project saved on the server.',
    )
  }

  if (!isGuid(projectId)) {
    return blocked(
      'INVALID_PROJECT_ID',
      'A valid server project identity is required.',
    )
  }

  // ----------------------------------------------------------
  // 5. Validate current workspace state
  // ----------------------------------------------------------

  if (!workspace) {
    return blocked(
      'WORKSPACE_UNAVAILABLE',
      'The server workspace is unavailable.',
    )
  }

  if (
    !sameId(
      workspace.projectId,
      projectId,
    )
  ) {
    return blocked(
      'WORKSPACE_PROJECT_MISMATCH',
      'The loaded workspace belongs to another project.',
    )
  }

  if (
    workspace.requiresReload
    || workspace.status === 'conflict'
  ) {
    return blocked(
      'WORKSPACE_RECONCILIATION_REQUIRED',
      'Refresh or reconcile the server workspace before execution.',
    )
  }

  if (
    workspace.status !== 'ready'
    || workspace.baseline === null
  ) {
    return blocked(
      'WORKSPACE_NOT_READY',
      'The server workspace must be ready before execution.',
    )
  }

  const baseline = workspace.baseline

  if (
    !sameId(
      baseline.project.id,
      projectId,
    )
  ) {
    return blocked(
      'WORKSPACE_PROJECT_MISMATCH',
      'The committed workspace belongs to another project.',
    )
  }

  // ----------------------------------------------------------
  // 6. Validate the committed revision
  // ----------------------------------------------------------

  if (baseline.revision === null) {
    return blocked(
      'COMMITTED_REVISION_REQUIRED',
      'Save the workspace before executing Python code.',
    )
  }

  const revision = baseline.revision

  try {
    validateWorkspaceRevision(revision)
  } catch {
    return blocked(
      'INVALID_COMMITTED_REVISION',
      'The committed revision metadata is invalid.',
    )
  }

  if (
    !isGuid(revision.id)
    || !sameId(
      revision.projectId,
      baseline.project.id,
    )
    || !sameId(
      revision.id,
      baseline.project.currentRevisionId,
    )
    || revision.revisionNumber
      !== baseline.project.currentRevisionNumber
  ) {
    return blocked(
      'WORKSPACE_REVISION_MISMATCH',
      'The committed revision does not match the loaded project head.',
    )
  }

  // ----------------------------------------------------------
  // 7. Never execute an unsaved workspace
  // ----------------------------------------------------------

  if (
    workspace.dirty
    || !areWorkspaceNodesEqual(
      workspace.nodes,
      baseline.nodes,
    )
  ) {
    return blocked(
      'UNSAVED_WORKSPACE',
      'Save your workspace changes before execution.',
    )
  }

  if (
    !isValidWorkspace(baseline.nodes)
  ) {
    return blocked(
      'INVALID_COMMITTED_WORKSPACE',
      'The committed source hierarchy is invalid.',
    )
  }

  // ----------------------------------------------------------
  // 8. Resolve direct or configured execution
  // ----------------------------------------------------------

  let entryPointFileId: string | null = null

  let configurationId: string | null = null

  let configurationVersion: number | null = null

  let configurationName: string | null = null

  let configuredPath: string | null = null

  let environmentProfileId: string | undefined

  let resourceProfileId: 'standard' | undefined
  let workingDirectory: string | undefined

  if (action.kind === 'run-file') {
    entryPointFileId = action.fileId
  } else {
    // --------------------------------------------------------
    // Configured execution requires the persisted catalog.
    // Local run settings are not authoritative.
    // --------------------------------------------------------

    if (!configurations) {
      return blocked(
        'CONFIGURATION_CATALOG_UNAVAILABLE',
        'The server run configuration catalog is unavailable.',
      )
    }

    if (
      configurations.status !== 'ready'
      || configurations.requiresRefresh
      || configurations.catalog === null
    ) {
      return blocked(
        'CONFIGURATION_CATALOG_NOT_READY',
        'Refresh the run configuration catalog before execution.',
      )
    }

    const catalog =
      configurations.catalog

    if (
      !matchesRunConfigurationWorkspace(
        catalog,
        {
          projectId: baseline.project.id,

          currentRevisionId: revision.id,

          currentRevisionNumber:
            revision.revisionNumber,
        },
      )
    ) {
      return blocked(
        'CONFIGURATION_REVISION_MISMATCH',
        'Run configurations refer to a different workspace revision.',
      )
    }

    if (
      configurations.activeConfigurationId
      === null
    ) {
      return blocked(
        'CONFIGURATION_REQUIRED',
        'Select a persisted run configuration first.',
      )
    }

    const selected =
      findServerRunConfiguration(
        catalog,
        configurations.activeConfigurationId,
      )

    if (!selected) {
      return blocked(
        'CONFIGURATION_NOT_FOUND',
        'The selected run configuration no longer exists.',
      )
    }

    const configuration =
      selected.configuration

    if (
      !sameId(
        configuration.projectId,
        baseline.project.id,
      )
    ) {
      return blocked(
        'CONFIGURATION_PROJECT_MISMATCH',
        'The selected configuration belongs to another project.',
      )
    }

    if (
      !sameId(
        selected.workspaceRevisionId,
        revision.id,
      )
    ) {
      return blocked(
        'CONFIGURATION_REVISION_MISMATCH',
        'The selected configuration was resolved against another revision.',
      )
    }

    if (
      selected.entryPoint.status !== 'available'
      || !selected.entryPoint.isAvailable
      || selected.entryPoint.path === null
    ) {
      return blocked(
        'CONFIGURATION_ENTRY_POINT_UNAVAILABLE',
        'The configured Python entry point is unavailable.',
      )
    }

    // --------------------------------------------------------
    // M05 runtime capability boundary
    // --------------------------------------------------------

    if (configuration.mode !== 'script') {
      return blocked(
        'UNSUPPORTED_EXECUTION_MODE',
        `Execution mode "${configuration.mode}" is not supported by the current SCRIPT runtime.`,
      )
    }

    if (
      Object.keys(
        configuration.parameters,
      ).length !== 0
    ) {
      return blocked(
        'UNSUPPORTED_PARAMETER_BINDING',
        'Parameter binding is not supported by the current execution runtime.',
      )
    }

    if (
      configuration.environmentProfileId
      !== null
    ) {
      if (
        !isExecutionIdentifier(
          configuration.environmentProfileId,
        )
      ) {
        return blocked(
          'INVALID_ENVIRONMENT_PROFILE',
          'The selected environment profile identifier is invalid.',
        )
      }

      // Approval and availability are decided
      // by the backend, never by the browser.

      environmentProfileId =
        configuration.environmentProfileId
    }

    if (
      configuration.resourceProfileId
      !== null
    ) {
      if (
        configuration.resourceProfileId
        !== 'standard'
      ) {
        return blocked(
          'UNSUPPORTED_RESOURCE_PROFILE',
          'Only the standard resource profile is supported.',
        )
      }

      resourceProfileId = 'standard'
    }

    workingDirectory = configuration.workingDirectory || undefined
    if (workingDirectory !== undefined && !baseline.nodes.some(node =>
      node.kind === 'folder' && getNodePath(baseline.nodes, node.id) === workingDirectory)) {
      return blocked('CONFIGURATION_ENTRY_POINT_UNAVAILABLE', 'The selected working directory no longer exists.')
    }

    entryPointFileId =
      configuration.entryPointFileId

    configurationId =
      configuration.id

    configurationVersion =
      configuration.version

    configurationName =
      configuration.name

    configuredPath =
      selected.entryPoint.path
  }

  // ----------------------------------------------------------
  // 9. Resolve the committed Python file
  // ----------------------------------------------------------

  if (
    !isExecutionIdentifier(
      entryPointFileId,
    )
  ) {
    return blocked(
      'PYTHON_FILE_REQUIRED',
      'Select a committed Python file to run.',
    )
  }

  const file = baseline.nodes.find(
    node => node.id === entryPointFileId,
  )

  if (!isRunnablePythonFile(file)) {
    return blocked(
      'PYTHON_FILE_REQUIRED',
      'The selected Python file is missing from the committed workspace.',
    )
  }

  let entryPointPath: string

  try {
    entryPointPath = getNodePath(
      baseline.nodes,
      file.id,
    )
  } catch {
    return blocked(
      'INVALID_ENTRY_POINT',
      'The committed Python entry-point path is invalid.',
    )
  }

  if (
    !entryPointPath
    || new TextEncoder().encode(
      entryPointPath,
    ).byteLength > 512
  ) {
    return blocked(
      'INVALID_ENTRY_POINT',
      'The committed entry-point path exceeds the supported path limits.',
    )
  }

  if (
    configuredPath !== null
    && configuredPath !== entryPointPath
  ) {
    return blocked(
      'CONFIGURATION_PATH_MISMATCH',
      'The configured path does not match the committed Python file.',
    )
  }

  // ----------------------------------------------------------
  // 10. Construct the exact QEC submission
  // ----------------------------------------------------------

  const submission =
    createScriptExecutionSubmission(
      baseline.project.id,
      revision.id,
      file.id,
    )

  if (environmentProfileId !== undefined) {
    submission.environmentProfileId =
      environmentProfileId
  }

  if (resourceProfileId !== undefined) {
    submission.resourceProfileId =
      resourceProfileId
  }

  if (workingDirectory !== undefined) submission.workingDirectory = workingDirectory

  // Every returned field is detached from the
  // mutable editor source tree and catalog.

  return {
    ok: true,

    target: {
      kind: action.kind,

      projectId: baseline.project.id,

      revisionId: revision.id,

      revisionNumber:
        revision.revisionNumber,

      archiveDigest:
        revision.archiveDigest,

      entryPointFileId: file.id,

      entryPointPath,

      configurationId,

      configurationVersion,

      configurationName,

      submission,
    },
  }
}

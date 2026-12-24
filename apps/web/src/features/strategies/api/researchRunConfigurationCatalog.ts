import {
  researchApi,
  ResearchApiError,
} from './researchApi'

import type {
  ProjectExecutionSettings,
} from '../types/runConfigurations'

// ============================================================
// 1. Server configuration contracts
// ============================================================

export const SERVER_EXECUTION_MODES = [
  'script',
  'research',
  'model',
  'backtest',
  'simulation',
] as const

export type ServerExecutionMode =
  typeof SERVER_EXECUTION_MODES[number]

export const SERVER_ENTRY_POINT_STATUSES = [
  'available',
  'missing',
  'not-python-file',
  'no-saved-workspace',
] as const

export type ServerEntryPointStatus =
  typeof SERVER_ENTRY_POINT_STATUSES[number]

export type ExecutionParameterValue =
  | null
  | boolean
  | number
  | string
  | ExecutionParameterValue[]
  | ExecutionParameters

export interface ExecutionParameters {
  [key: string]: ExecutionParameterValue
}

export interface ServerRunConfiguration {
  id: string
  projectId: string

  name: string
  entryPointFileId: string

  mode: ServerExecutionMode

  environmentProfileId: string | null
  resourceProfileId: string | null
  workingDirectory?: string

  parameters: ExecutionParameters

  version: number

  createdAtUtc: string
  updatedAtUtc: string
}

export interface ServerRunConfigurationEntryPoint {
  status: ServerEntryPointStatus

  path: string | null

  isAvailable: boolean
}

export interface ServerRunConfigurationView {
  configuration: ServerRunConfiguration

  entryPoint: ServerRunConfigurationEntryPoint

  workspaceRevisionId: string | null
}

export interface ServerRunConfigurationList {
  projectId: string

  currentRevisionId: string | null

  currentRevisionNumber: number

  items: ServerRunConfigurationView[]
}

// The transport is intentionally narrow.
//
// Runtime validation must not rely exclusively
// on TypeScript's HTTP response declarations.

export interface ResearchRunConfigurationTransport {
  listRunConfigurations(
    projectId: string,
    signal?: AbortSignal,
  ): Promise<unknown>

  getRunConfiguration(
    projectId: string,
    configurationId: string,
    signal?: AbortSignal,
  ): Promise<unknown>
}

export const SERVER_RUN_CONFIGURATION_LIMIT = 50

// ============================================================
// 2. Validation helpers
// ============================================================

function invalidRequest(message: string): never {
  throw new ResearchApiError(
    0,
    'INVALID_RUN_CONFIGURATION_REQUEST',
    message,
  )
}

function invalidResponse(message: string): never {
  throw new ResearchApiError(
    0,
    'INVALID_RUN_CONFIGURATION_RESPONSE',
    message,
  )
}

function isRecord(
  value: unknown,
): value is Record<string, unknown> {
  if (
    typeof value !== 'object'
    || value === null
    || Array.isArray(value)
  ) {
    return false
  }

  const prototype = Object.getPrototypeOf(value)

  return (
    prototype === Object.prototype
    || prototype === null
  )
}

function isGuid(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(
      value,
    )
    && value.toLowerCase()
      !== '00000000-0000-0000-0000-000000000000'
  )
}

function sameId(
  first: string,
  second: string,
): boolean {
  return first.toLowerCase() === second.toLowerCase()
}

function sameNullableId(
  first: string | null,
  second: string | null,
): boolean {
  if (first === null || second === null) {
    return first === second
  }

  return sameId(first, second)
}

function isIdentifier(
  value: unknown,
): value is string {
  // Matches the backend WorkspacePathRules
  // identifier length and permitted characters.

  return (
    typeof value === 'string'
    && /^[A-Za-z0-9_.:-]{1,128}$/.test(value)
  )
}

function isNullableIdentifier(
  value: unknown,
): value is string | null {
  return value === null || isIdentifier(value)
}

function isVersion(
  value: unknown,
): value is number {
  return (
    typeof value === 'number'
    && Number.isSafeInteger(value)
    && value >= 0
  )
}

function isConfigurationName(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && value.length >= 1
    && value.length <= 80
    && value.trim() === value
    && !/[\u0000-\u001f\u007f-\u009f]/u.test(value)
    && value.normalize('NFC') === value
  )
}

function isExecutionMode(
  value: unknown,
): value is ServerExecutionMode {
  return (
    typeof value === 'string'
    && SERVER_EXECUTION_MODES.some(
      (mode) => mode === value,
    )
  )
}

function isEntryPointStatus(
  value: unknown,
): value is ServerEntryPointStatus {
  return (
    typeof value === 'string'
    && SERVER_ENTRY_POINT_STATUSES.some(
      (status) => status === value,
    )
  )
}

function isUtcTimestamp(
  value: unknown,
): value is string {
  return (
    typeof value === 'string'
    && /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?(?:Z|\+00:00)$/.test(
      value,
    )
    && Number.isFinite(Date.parse(value))
  )
}

function validateProjectId(
  projectId: string,
): void {
  if (!isGuid(projectId)) {
    invalidRequest(
      'Invalid research project identifier.',
    )
  }
}

function validateConfigurationId(
  configurationId: string,
): void {
  if (!isGuid(configurationId)) {
    invalidRequest(
      'Invalid run configuration identifier.',
    )
  }
}

// ============================================================
// 3. Execution parameter decoding
// ============================================================

const parameterEncoder = new TextEncoder()

function utf8Length(value: string): number {
  return parameterEncoder.encode(value).length
}

function decodeParameters(
  value: unknown,
): ExecutionParameters {
  if (!isRecord(value)) {
    return invalidResponse(
      'Execution parameters must be a JSON object.',
    )
  }

  let nodeCount = 0

  function decodeValue(
    input: unknown,
    depth: number,
  ): ExecutionParameterValue {
    nodeCount++

    if (depth > 16 || nodeCount > 2048) {
      return invalidResponse(
        'Execution parameters exceed their structural limits.',
      )
    }

    if (
      input === null
      || typeof input === 'boolean'
    ) {
      return input
    }

    if (typeof input === 'number') {
      if (
        !Number.isFinite(input)
        || (
          Number.isInteger(input)
          && !Number.isSafeInteger(input)
        )
      ) {
        return invalidResponse(
          'A parameter number cannot be represented safely.',
        )
      }

      return input
    }

    if (typeof input === 'string') {
      if (utf8Length(input) > 8192) {
        return invalidResponse(
          'An execution parameter string exceeds its size limit.',
        )
      }

      return input
    }

    if (Array.isArray(input)) {
      if (input.length > 128) {
        return invalidResponse(
          'An execution parameter array contains too many items.',
        )
      }

      return input.map(
        (item) => decodeValue(item, depth + 1),
      )
    }

    if (isRecord(input)) {
      const entries = Object.entries(input)

      if (entries.length > 128) {
        return invalidResponse(
          'An execution parameter object contains too many properties.',
        )
      }

      // Object.fromEntries preserves ordinary JSON
      // property names such as "__proto__" without
      // invoking prototype setters.

      return Object.fromEntries(
        entries.map(([key, item]) => {
          if (utf8Length(key) > 128) {
            return invalidResponse(
              'An execution parameter property name is too long.',
            )
          }

          return [
            key,
            decodeValue(item, depth + 1),
          ]
        }),
      )
    }

    return invalidResponse(
      'Unsupported execution parameter value.',
    )
  }

  const decoded = decodeValue(value, 0)

  if (!isRecord(decoded)) {
    return invalidResponse(
      'Invalid execution parameter object.',
    )
  }

  return decoded as ExecutionParameters
}

// ============================================================
// 4. Decode one persisted configuration
// ============================================================

export function validWorkingDirectory(value: unknown): value is string {
  return typeof value === 'string' && new TextEncoder().encode(value).length <= 512
    && (value === '' || value.split('/').every(segment =>
      segment !== '' && segment !== '.' && segment !== '..'
      && !/[\u0000-\u001f\u007f\\:]/u.test(segment)))
}

export function decodeServerRunConfiguration(
  value: unknown,
  expectedProjectId: string,
  expectedConfigurationId?: string,
): ServerRunConfiguration {
  validateProjectId(expectedProjectId)

  if (expectedConfigurationId !== undefined) {
    validateConfigurationId(
      expectedConfigurationId,
    )
  }

  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid run configuration metadata.',
    )
  }

  const {
    id,
    projectId,
    name,
    entryPointFileId,
    mode,
    environmentProfileId,
    resourceProfileId,
    workingDirectory,
    parameters,
    version,
    createdAtUtc,
    updatedAtUtc,
  } = value

  if (!isGuid(id)) {
    return invalidResponse(
      'Invalid run configuration identifier.',
    )
  }

  if (
    expectedConfigurationId !== undefined
    && !sameId(id, expectedConfigurationId)
  ) {
    return invalidResponse(
      'The server returned a different run configuration.',
    )
  }

  if (
    !isGuid(projectId)
    || !sameId(projectId, expectedProjectId)
  ) {
    return invalidResponse(
      'The run configuration belongs to another project.',
    )
  }

  if (!isConfigurationName(name)) {
    return invalidResponse(
      'Invalid run configuration name.',
    )
  }

  if (!isIdentifier(entryPointFileId)) {
    return invalidResponse(
      'Invalid Python entry-point identifier.',
    )
  }

  if (!isExecutionMode(mode)) {
    return invalidResponse(
      'Unsupported research execution mode.',
    )
  }

  if (
    !isNullableIdentifier(environmentProfileId)
    || !isNullableIdentifier(resourceProfileId)
  ) {
    return invalidResponse(
      'Invalid execution profile identifier.',
    )
  }

  if (workingDirectory !== undefined && !validWorkingDirectory(workingDirectory)) {
    return invalidResponse('Invalid working directory.')
  }

  if (!isVersion(version)) {
    return invalidResponse(
      'Invalid run configuration version.',
    )
  }

  if (
    !isUtcTimestamp(createdAtUtc)
    || !isUtcTimestamp(updatedAtUtc)
    || Date.parse(updatedAtUtc)
      < Date.parse(createdAtUtc)
  ) {
    return invalidResponse(
      'Invalid run configuration lifecycle timestamps.',
    )
  }

  return {
    id,

    projectId,

    name,

    entryPointFileId,

    mode,

    environmentProfileId,

    resourceProfileId,
    ...(typeof workingDirectory === "string" ? { workingDirectory } : {}),

    parameters: decodeParameters(parameters),

    version,

    createdAtUtc,

    updatedAtUtc,
  }
}

// ============================================================
// 5. Decode entry-point availability
// ============================================================

function decodeEntryPoint(
  value: unknown,
  workspaceRevisionId: string | null,
): ServerRunConfigurationEntryPoint {
  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid run configuration entry-point metadata.',
    )
  }

  const {
    status,
    path,
    isAvailable,
  } = value

  if (!isEntryPointStatus(status)) {
    return invalidResponse(
      'Unsupported run configuration entry-point status.',
    )
  }

  if (
    typeof isAvailable !== 'boolean'
    || isAvailable !== (status === 'available')
  ) {
    return invalidResponse(
      'Entry-point availability is inconsistent.',
    )
  }

  const requiresPath =
    status === 'available'
    || status === 'not-python-file'

  if (requiresPath) {
    if (
      typeof path !== 'string'
      || path.trim().length === 0
    ) {
      return invalidResponse(
        'The resolved entry-point path is missing.',
      )
    }
  } else if (path !== null) {
    return invalidResponse(
      'An unavailable entry point has an unexpected path.',
    )
  }

  if (
    (workspaceRevisionId === null)
    !== (status === 'no-saved-workspace')
  ) {
    return invalidResponse(
      'Entry-point status does not match the saved workspace.',
    )
  }

  if (
    status === 'available'
    && (
      typeof path !== 'string'
      || !path.toLowerCase().endsWith('.py')
    )
  ) {
    return invalidResponse(
      'The available entry point is not a Python script.',
    )
  }

  return {
    status,

    path: path as string | null,

    isAvailable,
  }
}

// ============================================================
// 6. Decode a configuration view
// ============================================================

export function decodeServerRunConfigurationView(
  value: unknown,
  expectedProjectId: string,
  expectedConfigurationId?: string,
): ServerRunConfigurationView {
  validateProjectId(expectedProjectId)

  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid run configuration view.',
    )
  }

  const workspaceRevisionId =
    value.workspaceRevisionId

  if (
    workspaceRevisionId !== null
    && !isGuid(workspaceRevisionId)
  ) {
    return invalidResponse(
      'Invalid configuration workspace revision identifier.',
    )
  }

  return {
    configuration:
      decodeServerRunConfiguration(
        value.configuration,
        expectedProjectId,
        expectedConfigurationId,
      ),

    entryPoint:
      decodeEntryPoint(
        value.entryPoint,
        workspaceRevisionId,
      ),

    workspaceRevisionId,
  }
}

// ============================================================
// 7. Decode the complete server configuration catalog
// ============================================================

export function decodeServerRunConfigurationList(
  value: unknown,
  expectedProjectId: string,
): ServerRunConfigurationList {
  validateProjectId(expectedProjectId)

  if (!isRecord(value)) {
    return invalidResponse(
      'Invalid run configuration catalog.',
    )
  }

  const {
    projectId,
    currentRevisionId,
    currentRevisionNumber,
  } = value

  if (
    !isGuid(projectId)
    || !sameId(projectId, expectedProjectId)
  ) {
    return invalidResponse(
      'The run configuration catalog belongs to another project.',
    )
  }

  if (
    currentRevisionId !== null
    && !isGuid(currentRevisionId)
  ) {
    return invalidResponse(
      'Invalid current workspace revision identifier.',
    )
  }

  if (!isVersion(currentRevisionNumber)) {
    return invalidResponse(
      'Invalid current workspace revision number.',
    )
  }

  if (
    (currentRevisionId === null)
    !== (currentRevisionNumber === 0)
  ) {
    return invalidResponse(
      'The current workspace revision is inconsistent.',
    )
  }

  if (
    !Array.isArray(value.items)
    || value.items.length
      > SERVER_RUN_CONFIGURATION_LIMIT
  ) {
    return invalidResponse(
      'Invalid run configuration collection.',
    )
  }

  const ids = new Set<string>()
  const names = new Set<string>()

  const items = value.items.map((item) => {
    const view =
      decodeServerRunConfigurationView(
        item,
        projectId,
      )

    if (
      !sameNullableId(
        view.workspaceRevisionId,
        currentRevisionId,
      )
    ) {
      return invalidResponse(
        'A run configuration was resolved against a different workspace revision.',
      )
    }

    const configurationId =
      view.configuration.id.toLowerCase()

    if (ids.has(configurationId)) {
      return invalidResponse(
        'Duplicate run configuration identifier.',
      )
    }

    // Exact duplicate names are invalid.
    // The backend remains authoritative for
    // Unicode case-insensitive name uniqueness.

    if (names.has(view.configuration.name)) {
      return invalidResponse(
        'Duplicate run configuration name.',
      )
    }

    ids.add(configurationId)
    names.add(view.configuration.name)

    return view
  })

  return {
    projectId,

    currentRevisionId,

    currentRevisionNumber,

    items,
  }
}

// ============================================================
// 8. Catalog and workspace consistency
// ============================================================

export function matchesRunConfigurationWorkspace(
  catalog: ServerRunConfigurationList,

  workspace: {
    projectId: string
    currentRevisionId: string | null
    currentRevisionNumber: number
  },
): boolean {
  return (
    sameId(
      catalog.projectId,
      workspace.projectId,
    )
    && sameNullableId(
      catalog.currentRevisionId,
      workspace.currentRevisionId,
    )
    && catalog.currentRevisionNumber
      === workspace.currentRevisionNumber
  )
}

export function findServerRunConfiguration(
  catalog: ServerRunConfigurationList,

  configurationId: string,
): ServerRunConfigurationView | null {
  return (
    catalog.items.find(
      (item) =>
        sameId(
          item.configuration.id,
          configurationId,
        ),
    ) ?? null
  )
}

// ============================================================
// 9. Compatibility with existing execution controls
// ============================================================

export function projectServerRunSettings(
  catalog: ServerRunConfigurationList,

  activeConfigurationId: string | null,
): ProjectExecutionSettings {
  const active =
    activeConfigurationId !== null
      ? findServerRunConfiguration(
          catalog,
          activeConfigurationId,
        )
      : null

  return {
    activeConfigurationId:
      active?.configuration.id ?? null,

    configurations:
      catalog.items.map(({ configuration }) => ({
        id: configuration.id,

        name: configuration.name,

        entryPointFileId:
          configuration.entryPointFileId,
      })),
  }
}

// ============================================================
// 10. HTTP catalog adapter
// ============================================================

export function createResearchRunConfigurationCatalog(
  api: ResearchRunConfigurationTransport =
    researchApi,
) {
  async function list(
    projectId: string,

    signal?: AbortSignal,
  ): Promise<ServerRunConfigurationList> {
    validateProjectId(projectId)

    signal?.throwIfAborted()

    const response =
      await api.listRunConfigurations(
        projectId,
        signal,
      )

    signal?.throwIfAborted()

    return decodeServerRunConfigurationList(
      response,
      projectId,
    )
  }

  async function get(
    projectId: string,

    configurationId: string,

    signal?: AbortSignal,
  ): Promise<ServerRunConfigurationView> {
    validateProjectId(projectId)

    validateConfigurationId(
      configurationId,
    )

    signal?.throwIfAborted()

    const response =
      await api.getRunConfiguration(
        projectId,
        configurationId,
        signal,
      )

    signal?.throwIfAborted()

    return decodeServerRunConfigurationView(
      response,
      projectId,
      configurationId,
    )
  }

  return {
    list,

    get,
  }
}

// ============================================================
// 11. Public adapter type and singleton
// ============================================================

export type ResearchRunConfigurationCatalog =
  ReturnType<
    typeof createResearchRunConfigurationCatalog
  >

export const researchRunConfigurationCatalog =
  createResearchRunConfigurationCatalog()
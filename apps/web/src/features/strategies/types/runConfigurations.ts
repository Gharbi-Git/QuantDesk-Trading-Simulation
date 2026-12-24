import { getNodePath, resolveEditorLanguage } from './workspace'

import type {
  WorkspaceFile,
  WorkspaceNode,
} from './workspace'

export type RunConfiguration = {
  id: string
  name: string
  entryPointFileId: string
}

export type ProjectExecutionSettings = {
  activeConfigurationId: string | null
  configurations: RunConfiguration[]
}

export const MAX_RUN_CONFIGURATIONS = 50

export function isRunnablePythonFile(
  node: WorkspaceNode | null | undefined,
): node is WorkspaceFile {
  return node?.kind === 'file' && !node.binary &&
    resolveEditorLanguage(node.name) === 'python'
}

export function normalizeRunSettings(
  raw: unknown,
  nodes: WorkspaceNode[],
): ProjectExecutionSettings {
  // Initialize old projects once.
  // Never replace an explicitly empty configuration list.

  if (raw === undefined) {
    const file = nodes.find(
      (node) =>
        node.parentId === null &&
        node.name === 'main.py' &&
        isRunnablePythonFile(node),
    )

    if (file) {
      return {
        activeConfigurationId: 'default-main',
        configurations: [
          {
            id: 'default-main',
            name: 'Main',
            entryPointFileId: file.id,
          },
        ],
      }
    }
  }

  const value =
    raw && typeof raw === 'object'
      ? raw as Record<string, unknown>
      : {}

  const configurations: RunConfiguration[] = []

  const ids = new Set<string>()
  const names = new Set<string>()

  if (Array.isArray(value.configurations)) {
    for (const item of value.configurations) {
      if (
        configurations.length >=
        MAX_RUN_CONFIGURATIONS
      ) {
        break
      }

      if (
        !item ||
        typeof item.id !== 'string' ||
        !item.id ||
        typeof item.name !== 'string' ||
        typeof item.entryPointFileId !== 'string' ||
        !item.entryPointFileId
      ) {
        continue
      }

      const name = item.name.trim()

      if (
        !name ||
        name.length > 80 ||
        ids.has(item.id) ||
        names.has(name.toLowerCase())
      ) {
        continue
      }

      ids.add(item.id)
      names.add(name.toLowerCase())

      configurations.push({
        id: item.id,
        name,
        entryPointFileId: item.entryPointFileId,
      })
    }
  }

  return {
    configurations,
    activeConfigurationId:
      configurations.some(
        (config) =>
          config.id === value.activeConfigurationId,
      )
        ? value.activeConfigurationId as string
        : null,
  }
}

export function validateRunSettings(
  settings: ProjectExecutionSettings,
  nodes: WorkspaceNode[],
  previousSettings?: ProjectExecutionSettings,
): string | null {
  if (
    settings.configurations.length >
    MAX_RUN_CONFIGURATIONS
  ) {
    return 'At most 50 run configurations are allowed.'
  }

  const ids = new Set<string>()
  const names = new Set<string>()

  for (const config of settings.configurations) {
    const name = config.name.trim()

    if (!name || name.length > 80) {
      return 'Configuration names must contain 1 to 80 characters.'
    }

    if (!config.id || ids.has(config.id)) {
      return 'Duplicate or invalid configuration ID.'
    }

    if (names.has(name.toLowerCase())) {
      return 'Configuration names must be unique.'
    }

    // Retain existing broken references, but never introduce a new one.
    // Execution still independently validates the selected target.
    const retainedTarget = Boolean(config.entryPointFileId) &&
      previousSettings?.configurations.some(
        (previous) => previous.id === config.id &&
          previous.entryPointFileId === config.entryPointFileId,
      )

    if (
      !isRunnablePythonFile(
        nodes.find(
          (node) =>
            node.id === config.entryPointFileId,
        ),
      ) && !retainedTarget
    ) {
      return 'Select an existing Python script for ' +
        name + '.'
    }

    ids.add(config.id)
    names.add(name.toLowerCase())
  }

  if (
    settings.activeConfigurationId !== null &&
    !ids.has(settings.activeConfigurationId)
  ) {
    return 'The selected configuration does not exist.'
  }

  return null
}

export function newRunConfiguration(
  configurations: RunConfiguration[],
  fileId: string,
  baseName: string,
): RunConfiguration {
  let name =
    baseName.trim().slice(0, 80) || 'Python'

  const base = name

  for (
    let index = 2;
    configurations.some(
      (config) =>
        config.name.trim().toLowerCase() ===
        name.toLowerCase(),
    );
    index++
  ) {
    const suffix = ' ' + index

    name =
      base.slice(0, 80 - suffix.length) +
      suffix
  }

  return {
    id: crypto.randomUUID(),
    name,
    entryPointFileId: fileId,
  }
}

export function resolveRunConfiguration(
  settings: ProjectExecutionSettings,
  nodes: WorkspaceNode[],
):
  | {
      ok: true
      file: WorkspaceFile
      configuration: RunConfiguration
    }
  | {
      ok: false
      reason: string
    } {
  const configuration =
    settings.configurations.find(
      (config) =>
        config.id === settings.activeConfigurationId,
    )

  if (!configuration) {
    return {
      ok: false,
      reason:
        'Select or create a run configuration first.',
    }
  }

  const file = nodes.find(
    (node) =>
      node.id === configuration.entryPointFileId,
  )

  if (!isRunnablePythonFile(file)) {
    return {
      ok: false,
      reason:
        'Python script missing or invalid for configuration: ' +
        configuration.name,
    }
  }

  return {
    ok: true,
    configuration,
    file,
  }
}

export function configurationPath(
  config: RunConfiguration,
  nodes: WorkspaceNode[],
): string | null {
  const file = nodes.find(
    (node) =>
      node.id === config.entryPointFileId,
  )

  return isRunnablePythonFile(file)
    ? getNodePath(nodes, file.id)
    : null
}

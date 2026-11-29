import { getNodePath } from './workspace'

import type {
  WorkspaceFile,
  WorkspaceNode,
} from './workspace'

export type ExecutionAction =
  | { kind: 'run-file'; fileId: string | null }
  | { kind: 'run-project' }
  | { kind: 'stop' }

export function isRunnablePythonFile(
  node: WorkspaceNode | undefined | null,
): node is WorkspaceFile {
  return node?.kind === 'file' &&
    /\.py$/i.test(node.name)
}

type EntryPoint =
  | { ok: true; file: WorkspaceFile }
  | { ok: false; reason: string }

export function resolveProjectEntryPoint(
  nodes: WorkspaceNode[],
): EntryPoint {
  const manifest = nodes.find(
    (node) =>
      node.parentId === null &&
      node.name === 'quantdesk.json',
  )

  let entryPoint = 'main.py'

  if (manifest) {
    if (manifest.kind !== 'file') {
      return {
        ok: false,
        reason: 'quantdesk.json must be a file.',
      }
    }

    try {
      const parsed: unknown =
        JSON.parse(manifest.content)

      if (
        !parsed ||
        typeof parsed !== 'object' ||
        Array.isArray(parsed)
      ) {
        throw new Error('Invalid manifest')
      }

      const value =
        (parsed as Record<string, unknown>).entryPoint

      if (
        typeof value !== 'string' ||
        !value.trim()
      ) {
        throw new Error('Missing entry point')
      }

      entryPoint = value
    } catch {
      return {
        ok: false,
        reason:
          'quantdesk.json must contain a valid entryPoint.',
      }
    }
  }

  const segments = entryPoint.split('/')

  if (
    entryPoint.includes('\\') ||
    entryPoint.includes(':') ||
    segments.some(
      (part) =>
        !part ||
        part === '.' ||
        part === '..',
    )
  ) {
    return {
      ok: false,
      reason:
        'The entry point must be a relative project path.',
    }
  }

  const file = nodes.find(
    (node) =>
      isRunnablePythonFile(node) &&
      getNodePath(nodes, node.id) === entryPoint,
  )

  if (!isRunnablePythonFile(file)) {
    return {
      ok: false,
      reason:
        'Python entry point not found: ' + entryPoint,
    }
  }

  return { ok: true, file }
}

// UI-only intent handling.
// No execution, persistence or job creation.

export function describeExecutionAction(
  action: ExecutionAction,
  nodes: WorkspaceNode[],
): string {
  if (action.kind === 'stop') {
    return 'No active execution to stop. Runtime not connected.'
  }

  const target = action.kind === 'run-project'
    ? resolveProjectEntryPoint(nodes)
    : (() : EntryPoint => {
        const file = nodes.find(
          (node) => node.id === action.fileId,
        )

        return isRunnablePythonFile(file)
          ? { ok: true, file }
          : {
              ok: false,
              reason: 'Select a Python file to run.',
            }
      })()

  if (!target.ok) {
    return 'Execution not submitted: ' + target.reason
  }

  return (
    'Execution not submitted: ' +
    getNodePath(nodes, target.file.id) +
    '. Python runtime is not connected.'
  )
}

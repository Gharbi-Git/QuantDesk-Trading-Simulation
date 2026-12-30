import type { WorkspaceNode } from './workspace'

export type WorkbenchActivity =
  | 'explorer'
  | 'search'
  | 'libraries'

export function normalizeWorkbenchActivity(
  value: unknown,
): WorkbenchActivity {
  return value === 'search' || value === 'libraries'
    ? value
    : 'explorer'
}

export type DependencyDeclaration = {
  line: number
  text: string
}

export type DependencyManifest =
  | { kind: 'missing' }
  | { kind: 'not-file' }
  | {
      kind: 'file'
      fileId: string
      declarations: DependencyDeclaration[]
    }

// Display source declarations only.
// This is deliberately not a pip parser,
// dependency resolver, package approval check
// or environment inventory.

export function inspectDependencyManifest(
  nodes: readonly WorkspaceNode[],
): DependencyManifest {
  const node = nodes.find(
    (item) =>
      item.parentId === null &&
      item.name === 'requirements.txt',
  )

  if (!node) {
    return { kind: 'missing' }
  }

  if (node.kind !== 'file' || node.binary) {
    return { kind: 'not-file' }
  }

  const declarations = node.content
    .split(/\r\n|\n|\r/)
    .map((text, index) => ({
      line: index + 1,
      text: text.trim(),
    }))
    .filter(
      ({ text }) =>
        text.length > 0 &&
        !text.startsWith('#'),
    )

  return {
    kind: 'file',
    fileId: node.id,
    declarations,
  }
}

export const unavailableEnvironment = {
  status: 'unavailable',
  label: 'Runtime unavailable',
  detail: 'The Python environment service is not connected.',
} as const

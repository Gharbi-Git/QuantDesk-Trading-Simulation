
export type WorkspaceFolder = {
  id: string
  parentId: string | null
  name: string
  kind: 'folder'
}

export type WorkspaceFile = {
  id: string
  parentId: string | null
  name: string
  kind: 'file'
  content: string
  /** Base64 only in the transport/working copy; persisted ZIP stores native bytes. */
  binary?: true
}

export type WorkspaceNode = WorkspaceFile | WorkspaceFolder

export type NodeKind = WorkspaceNode['kind']

export function resolveEditorLanguage(filename: string): 'python' | 'markdown' | 'plaintext' {
  const lower = filename.toLowerCase()
  if (lower.endsWith('.py')) return 'python'
  if (lower.endsWith('.md')) return 'markdown'
  return 'plaintext'
}

export const PROJECT_NAME = 'momentum-research'

export const initialWorkspace: WorkspaceNode[] = [
  {
    id: 'main',
    parentId: null,
    kind: 'file',
    name: 'main.py',
    content: `import pandas as pd
from signals import moving_average


def research(prices: pd.Series):
    fast = moving_average(prices, 20)
    slow = moving_average(prices, 50)

    signal = (fast > slow).astype(int)

    return signal
`,
  },
  {
    id: 'signals',
    parentId: null,
    kind: 'file',
    name: 'signals.py',
    content: `import pandas as pd


def moving_average(
    prices: pd.Series,
    window: int
) -> pd.Series:
    return prices.rolling(window).mean()
`,
  },
  {
    id: 'requirements',
    parentId: null,
    kind: 'file',
    name: 'requirements.txt',
    content: `numpy
pandas
matplotlib
`,
  },
  {
    id: 'readme',
    parentId: null,
    kind: 'file',
    name: 'README.md',
    content: `# Momentum Research

An exploratory moving-average strategy.

## Research objectives

- Investigate momentum signals
- Compare moving-average windows
- Evaluate historical performance
`,
  },
]

export function isFile(
  node: WorkspaceNode,
): node is WorkspaceFile {
  return node.kind === 'file'
}

export function getChildren(
  nodes: WorkspaceNode[],
  parentId: string | null,
): WorkspaceNode[] {
  return nodes
    .filter((node) => node.parentId === parentId)
    .sort((a, b) => {
      if (a.kind !== b.kind) {
        return a.kind === 'folder' ? -1 : 1
      }

      return a.name.localeCompare(b.name)
    })
}

export function getNodePath(
  nodes: WorkspaceNode[],
  id: string,
): string {
  const segments: string[] = []
  const visited = new Set<string>()

  let current = nodes.find((node) => node.id === id)

  while (current) {
    if (visited.has(current.id)) {
      throw new Error('Circular workspace hierarchy.')
    }

    visited.add(current.id)
    segments.unshift(current.name)

    const parentId = current.parentId

    current = nodes.find(
      (node) => node.id === parentId,
    )
  }

  return segments.join('/')
}

export function validateName(
  nodes: WorkspaceNode[],
  parentId: string | null,
  rawName: string,
  excludeId?: string,
): string | null {
  const name = rawName.trim()

  if (!name) {
    return 'A name is required.'
  }

  if (name.length > 120) {
    return 'The name is too long.'
  }

  if (
    name === '.' ||
    name === '..' ||
    /[<>:"\/\\|?*\x00-\x1f]/.test(name) ||
    name.endsWith('.')
  ) {
    return 'The name contains invalid characters.'
  }

  if (
    /^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)/i
      .test(name)
  ) {
    return 'This name is reserved.'
  }

  if (
    parentId !== null &&
    !nodes.some(
      (node) =>
        node.id === parentId &&
        node.kind === 'folder',
    )
  ) {
    return 'The parent folder does not exist.'
  }

  const duplicate = nodes.some(
    (node) =>
      node.parentId === parentId &&
      node.id !== excludeId &&
      node.name.toLowerCase() === name.toLowerCase(),
  )

  if (duplicate) {
    return 'An item with this name already exists.'
  }

  return null
}

export function getSubtreeIds(
  nodes: WorkspaceNode[],
  id: string,
): Set<string> {
  const result = new Set<string>([id])
  const queue = [id]

  while (queue.length > 0) {
    const parentId = queue.shift()!

    for (const node of nodes) {
      if (
        node.parentId === parentId &&
        !result.has(node.id)
      ) {
        result.add(node.id)
        queue.push(node.id)
      }
    }
  }

  return result
}

export function getDuplicateName(
  nodes: WorkspaceNode[],
  file: WorkspaceFile,
): string {
  const dotIndex = file.name.lastIndexOf('.')

  const base =
    dotIndex > 0
      ? file.name.slice(0, dotIndex)
      : file.name

  const extension =
    dotIndex > 0
      ? file.name.slice(dotIndex)
      : ''

  for (let index = 1; ; index++) {
    const suffix =
      index === 1 ? ' copy' : ` copy ${index}`

    const available =
      120 - suffix.length - extension.length

    const candidate =
      `${base.slice(0, Math.max(1, available))}${suffix}${extension}`

    const exists = nodes.some(
      (node) =>
        node.parentId === file.parentId &&
        node.name.toLowerCase() === candidate.toLowerCase(),
    )

    if (!exists) return candidate
  }
}

export function isValidWorkspace(
  value: unknown,
): value is WorkspaceNode[] {
  if (!Array.isArray(value)) return false

  const ids = new Set<string>()

  for (const node of value) {
    if (
      !node ||
      typeof node !== 'object' ||
      typeof node.id !== 'string' ||
      !node.id ||
      typeof node.name !== 'string' ||
      !(node.parentId === null ||
        typeof node.parentId === 'string') ||
      !['file', 'folder'].includes(node.kind)
    ) {
      return false
    }

    if (
      node.kind === 'file' &&
      (typeof node.content !== 'string' || (node.binary !== undefined && node.binary !== true))
    ) {
      return false
    }

    if (node.kind === 'folder' && node.binary !== undefined) return false
    if (ids.has(node.id)) return false

    ids.add(node.id)
  }

  const nodes = value as WorkspaceNode[]

  for (const node of nodes) {
    if (
      node.name !== node.name.trim() ||
      validateName(
        nodes,
        node.parentId,
        node.name,
        node.id,
      )
    ) {
      return false
    }

    try {
      getNodePath(nodes, node.id)
    } catch {
      return false
    }
  }

  return true
}

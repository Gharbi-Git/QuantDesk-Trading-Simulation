
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  moveWorkspaceNode,
  validateWorkspaceMove,
} from '../types/workspaceMoves'

import {
  getNodePath,
  isValidWorkspace,
} from '../types/workspace'

import type {
  WorkspaceNode,
} from '../types/workspace'

const nodes: WorkspaceNode[] = [
  {
    id: 'experiments',
    name: 'Experiments',
    kind: 'folder',
    parentId: null,
  },
  {
    id: 'models',
    name: 'Models',
    kind: 'folder',
    parentId: 'experiments',
  },
  {
    id: 'main',
    name: 'main.py',
    kind: 'file',
    parentId: null,
    content: 'print("main")',
  },
  {
    id: 'analysis',
    name: 'analysis.py',
    kind: 'file',
    parentId: 'experiments',
    content: 'print("analysis")',
  },
  {
    id: 'pricing',
    name: 'pricing.py',
    kind: 'file',
    parentId: 'models',
    content: 'print("pricing")',
  },
]

describe('Workspace drag-and-drop operations', () => {
  it('moves a file into a folder without changing its identity or contents', () => {
    const next = moveWorkspaceNode(
      nodes,
      'main',
      'experiments',
    )

    expect(
      next.find((node) => node.id === 'main'),
    ).toEqual({
      id: 'main',
      name: 'main.py',
      kind: 'file',
      parentId: 'experiments',
      content: 'print("main")',
    })
  })

  it('moves a nested file back to the project root', () => {
    const next = moveWorkspaceNode(
      nodes,
      'analysis',
      null,
    )

    expect(
      next.find((node) => node.id === 'analysis')
        ?.parentId,
    ).toBeNull()

    expect(
      getNodePath(next, 'analysis'),
    ).toBe('analysis.py')
  })

  it('moves an entire folder with its descendants', () => {
    const next = moveWorkspaceNode(
      nodes,
      'models',
      null,
    )

    expect(
      getNodePath(next, 'pricing'),
    ).toBe('Models/pricing.py')

    expect(
      next.find((node) => node.id === 'pricing')
        ?.parentId,
    ).toBe('models')

    expect(
      isValidWorkspace(next),
    ).toBe(true)
  })

  it('does not modify a file when dropped into its current directory', () => {
    expect(
      moveWorkspaceNode(
        nodes,
        'analysis',
        'experiments',
      ),
    ).toBe(nodes)
  })

  it('rejects conflicting filenames case-insensitively', () => {
    const conflictingNodes: WorkspaceNode[] = [
      ...nodes,
      {
        id: 'existing',
        name: 'MAIN.py',
        kind: 'file',
        parentId: 'experiments',
        content: 'existing content',
      },
    ]

    expect(
      validateWorkspaceMove(
        conflictingNodes,
        'main',
        'experiments',
      ),
    ).not.toBeNull()

    expect(() =>
      moveWorkspaceNode(
        conflictingNodes,
        'main',
        'experiments',
      ),
    ).toThrow()
  })

  it('rejects nonexistent destinations and file destinations', () => {
    expect(() =>
      moveWorkspaceNode(
        nodes,
        'analysis',
        'missing-folder',
      ),
    ).toThrow()

    expect(() =>
      moveWorkspaceNode(
        nodes,
        'analysis',
        'main',
      ),
    ).toThrow()
  })

  it('rejects nonexistent source nodes', () => {
    expect(() =>
      moveWorkspaceNode(
        nodes,
        'missing-file',
        null,
      ),
    ).toThrow()
  })

  it('prevents moving folders into themselves or their descendants', () => {
    expect(() =>
      moveWorkspaceNode(
        nodes,
        'experiments',
        'experiments',
      ),
    ).toThrow()

    expect(() =>
      moveWorkspaceNode(
        nodes,
        'experiments',
        'models',
      ),
    ).toThrow()
  })

  it('preserves the original workspace and creates a valid new hierarchy', () => {
    const before = JSON.stringify(nodes)

    const next = moveWorkspaceNode(
      nodes,
      'pricing',
      null,
    )

    expect(
      JSON.stringify(nodes),
    ).toBe(before)

    expect(next).not.toBe(nodes)

    expect(next).toHaveLength(nodes.length)

    expect(
      isValidWorkspace(next),
    ).toBe(true)
  })
})

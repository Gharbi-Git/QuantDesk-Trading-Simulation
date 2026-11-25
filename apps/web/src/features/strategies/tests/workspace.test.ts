
import { describe, expect, it } from 'vitest'

import {
  getChildren,
  getDuplicateName,
  getNodePath,
  getSubtreeIds,
  initialWorkspace,
  isValidWorkspace,
  validateName,
} from '../types/workspace'

import type {
  WorkspaceNode,
  WorkspaceFile,
} from '../types/workspace'

const nodes: WorkspaceNode[] = [
  {
    id: 'folder-1',
    kind: 'folder',
    name: 'strategies',
    parentId: null,
  },
  {
    id: 'folder-2',
    kind: 'folder',
    name: 'signals',
    parentId: 'folder-1',
  },
  {
    id: 'file-1',
    kind: 'file',
    name: 'main.py',
    parentId: 'folder-1',
    content: 'print("research")',
  },
  {
    id: 'file-2',
    kind: 'file',
    name: 'momentum.py',
    parentId: 'folder-2',
    content: '',
  },
]

describe('Research workspace', () => {
  it('validates the initial workspace', () => {
    expect(
      isValidWorkspace(initialWorkspace),
    ).toBe(true)
  })

  it('validates a nested workspace', () => {
    expect(isValidWorkspace(nodes)).toBe(true)
  })

  it('rejects empty filenames', () => {
    expect(
      validateName(nodes, null, ''),
    ).not.toBeNull()
  })

  it('rejects invalid path characters', () => {
    expect(
      validateName(nodes, null, '../main.py'),
    ).not.toBeNull()
  })

  it('rejects Windows reserved filenames', () => {
    expect(
      validateName(nodes, null, 'CON.py'),
    ).not.toBeNull()
  })

  it('rejects duplicate sibling filenames', () => {
    expect(
      validateName(nodes, 'folder-1', 'MAIN.py'),
    ).not.toBeNull()
  })

  it('allows identical filenames in different folders', () => {
    expect(
      validateName(nodes, 'folder-2', 'main.py'),
    ).toBeNull()
  })

  it('allows an unchanged filename during renaming', () => {
    expect(
      validateName(
        nodes,
        'folder-1',
        'main.py',
        'file-1',
      ),
    ).toBeNull()
  })

  it('constructs nested relative paths', () => {
    expect(
      getNodePath(nodes, 'file-2'),
    ).toBe('strategies/signals/momentum.py')
  })

  it('displays folders before files', () => {
    expect(
      getChildren(nodes, 'folder-1')
        .map((node) => node.id),
    ).toEqual(['folder-2', 'file-1'])
  })

  it('finds all descendants for recursive deletion', () => {
    expect(
      [...getSubtreeIds(nodes, 'folder-1')].sort(),
    ).toEqual(
      ['folder-1', 'folder-2', 'file-1', 'file-2']
        .sort(),
    )
  })

  it('generates duplicate filenames', () => {
    const file = nodes.find(
      (node) => node.id === 'file-1',
    ) as WorkspaceFile

    expect(
      getDuplicateName(nodes, file),
    ).toBe('main copy.py')
  })

  it('rejects invalid parent folders', () => {
    expect(
      validateName(nodes, 'missing', 'test.py'),
    ).not.toBeNull()
  })

  it('rejects duplicate node identifiers', () => {
    expect(
      isValidWorkspace([...nodes, nodes[0]]),
    ).toBe(false)
  })

  it('rejects circular folder hierarchies', () => {
    const cyclic = nodes.map((node) =>
      node.id === 'folder-1'
        ? { ...node, parentId: 'folder-2' }
        : node,
    )

    expect(
      isValidWorkspace(cyclic),
    ).toBe(false)
  })
})

import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  describeExecutionAction,
  isRunnablePythonFile,
  resolveProjectEntryPoint,
} from '../types/executionActions'

import type {
  WorkspaceNode,
} from '../types/workspace'

import {
  workbenchCommands,
  rankPaletteItems,
} from '../types/commands'

import {
  normalizeShortcutOverrides,
  getShortcutLabel,
  resolveConfiguredShortcut,
} from '../types/shortcutPreferences'

const nodes: WorkspaceNode[] = [
  {
    id: 'main',
    kind: 'file',
    parentId: null,
    name: 'main.py',
    content: 'print(1)',
  },
  {
    id: 'dir',
    kind: 'folder',
    parentId: null,
    name: 'models',
  },
  {
    id: 'price',
    kind: 'file',
    parentId: 'dir',
    name: 'pricing.py',
    content: '',
  },
  {
    id: 'readme',
    kind: 'file',
    parentId: null,
    name: 'README.md',
    content: '',
  },
  {
    id: 'folder-py',
    kind: 'folder',
    parentId: null,
    name: 'folder.py',
  },
]

function manifest(
  content: string,
): WorkspaceNode {
  return {
    id: 'manifest',
    kind: 'file',
    parentId: null,
    name: 'quantdesk.json',
    content,
  }
}

describe('Research execution actions', () => {

  it('only accepts Python files, not directories or documents', () => {
    expect(
      nodes.map(isRunnablePythonFile),
    ).toEqual([
      true,
      false,
      true,
      false,
      false,
    ])

    expect(
      isRunnablePythonFile(undefined),
    ).toBe(false)

    expect(
      isRunnablePythonFile({
        ...nodes[0],
        name: 'MAIN.PY',
      }),
    ).toBe(true)
  })

  it('uses root main.py if no manifest exists', () => {
    expect(
      resolveProjectEntryPoint(nodes),
    ).toEqual({
      ok: true,
      file: nodes[0],
    })

    expect(
      resolveProjectEntryPoint(nodes.slice(1)).ok,
    ).toBe(false)
  })

  it('resolves a configured nested entry point', () => {
    expect(
      resolveProjectEntryPoint([
        ...nodes,
        manifest('{"entryPoint":"models/pricing.py"}'),
      ]),
    ).toEqual({
      ok: true,
      file: nodes[2],
    })
  })

  it('rejects invalid manifests and unsafe or missing entry points without fallback', () => {
    for (const value of [
      '{',
      'null',
      '{}',
      '{"entryPoint":12}',
    ]) {
      expect(
        resolveProjectEntryPoint([
          ...nodes,
          manifest(value),
        ]).ok,
      ).toBe(false)
    }

    for (const entryPoint of [
      '../main.py',
      '/main.py',
      'models/../main.py',
      'README.md',
      'missing.py',
      'models\\pricing.py',
    ]) {
      expect(
        resolveProjectEntryPoint([
          ...nodes,
          manifest(
            JSON.stringify({ entryPoint }),
          ),
        ]).ok,
      ).toBe(false)
    }
  })

  it('targets the explicitly requested file, including a nested file', () => {
    expect(
      describeExecutionAction(
        {
          kind: 'run-file',
          fileId: 'price',
        },
        nodes,
      ),
    ).toBe(
      'Execution not submitted: models/pricing.py. Python runtime is not connected.',
    )

    expect(
      describeExecutionAction(
        {
          kind: 'run-file',
          fileId: 'readme',
        },
        nodes,
      ),
    ).toBe(
      'Execution not submitted: Select a Python file to run.',
    )
  })

  it('reports unavailable execution without inventing a successful run', () => {
    expect(
      describeExecutionAction(
        { kind: 'run-project' },
        nodes,
      ),
    ).toContain(
      'Execution not submitted: main.py',
    )

    expect(
      describeExecutionAction(
        { kind: 'stop' },
        nodes,
      ),
    ).toContain('No active execution')
  })

  it('registers commands and customizable shortcuts without reserving new defaults', () => {
    expect(
      rankPaletteItems(
        workbenchCommands,
        'run file',
      )[0]?.id,
    ).toBe('run-file')

    expect(
      rankPaletteItems(
        workbenchCommands,
        'run project',
      )[0]?.id,
    ).toBe('run-project')

    expect(
      rankPaletteItems(
        workbenchCommands,
        'execution stop',
      )[0]?.id,
    ).toBe('stop-execution')

    expect(
      getShortcutLabel('run-file', {}),
    ).toBe('Unassigned')

    const overrides =
      normalizeShortcutOverrides({
        'run-file': 'Alt+Shift+U',
        save: 'Alt+Shift+S',
      })

    expect(overrides).toEqual({
      'run-file': 'Alt+Shift+U',
      save: 'Alt+Shift+S',
    })

    expect(
      resolveConfiguredShortcut(
        {
          key: 'u',
          altKey: true,
          shiftKey: true,
          ctrlKey: false,
          metaKey: false,
        } as KeyboardEvent,
        overrides,
      ),
    ).toBe('run-file')
  })
})

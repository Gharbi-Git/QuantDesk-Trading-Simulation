import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  describeExecutionAction,
  isRunnablePythonFile,
} from '../types/executionActions'

import {
  normalizeRunSettings,
} from '../types/runConfigurations'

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
]

const settings = normalizeRunSettings(
  undefined,
  nodes,
)

describe('Research execution actions', () => {
  it('accepts Python files only', () => {
    expect(
      nodes.map(isRunnablePythonFile),
    ).toEqual([true, false, true, false])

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

  it('runs the explicitly selected Python file', () => {
    expect(
      describeExecutionAction(
        { kind: 'run-file', fileId: 'price' },
        nodes,
        settings,
      ),
    ).toBe(
      'Execution not submitted: models/pricing.py. Python runtime is not connected.',
    )
  })

  it('rejects missing files and non-Python files', () => {
    for (const fileId of ['readme', 'dir', 'missing', null]) {
      expect(
        describeExecutionAction(
          { kind: 'run-file', fileId },
          nodes,
          settings,
        ),
      ).toContain(
        'Select a Python file to run.',
      )
    }
  })

  it('uses the selected named configuration', () => {
    expect(
      describeExecutionAction(
        { kind: 'run-project' },
        nodes,
        {
          activeConfigurationId: 'pricing',
          configurations: [
            {
              id: 'pricing',
              name: 'Option Pricing',
              entryPointFileId: 'price',
            },
          ],
        },
      ),
    ).toContain(
      'models/pricing.py (Configuration: Option Pricing)',
    )
  })

  it('does not fall back to main.py for invalid or absent configurations', () => {
    expect(
      describeExecutionAction(
        { kind: 'run-project' },
        nodes,
        {
          activeConfigurationId: 'invalid',
          configurations: [
            {
              id: 'invalid',
              name: 'Missing script',
              entryPointFileId: 'missing',
            },
          ],
        },
      ),
    ).toContain('Python script missing or invalid')

    expect(
      describeExecutionAction(
        { kind: 'run-project' },
        nodes,
        {
          activeConfigurationId: null,
          configurations: [],
        },
      ),
    ).toContain(
      'Select or create a run configuration first.',
    )
  })

  it('does not create a job or claim execution success', () => {
    expect(
      describeExecutionAction(
        { kind: 'run-project' },
        nodes,
        settings,
      ),
    ).toContain('Execution not submitted:')

    expect(
      describeExecutionAction(
        { kind: 'stop' },
        nodes,
        settings,
      ),
    ).toContain('No active execution')
  })

  it('keeps execution commands and legacy shortcut bindings', () => {
    expect(
      rankPaletteItems(
        workbenchCommands,
        'run configuration',
      )[0]?.id,
    ).toBe('run-project')

    expect(
      rankPaletteItems(
        workbenchCommands,
        'edit run configurations',
      )[0]?.id,
    ).toBe('edit-run-configurations')

    expect(
      getShortcutLabel(
        'edit-run-configurations',
        {},
      ),
    ).toBe('Unassigned')

    const overrides =
      normalizeShortcutOverrides({
        'run-project': 'Alt+Shift+U',
        save: 'Alt+Shift+S',
      })

    expect(overrides).toEqual({
      'run-project': 'Alt+Shift+U',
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
    ).toBe('run-project')
  })
})

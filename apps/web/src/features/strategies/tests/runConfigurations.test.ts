import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  normalizeRunSettings,
  isRunnablePythonFile,
  validateRunSettings,
  newRunConfiguration,
  resolveRunConfiguration,
  configurationPath,
} from '../types/runConfigurations'

import {
  createProject,
  loadProjects,
  readProjectNodes,
  saveProjectRunSettings,
} from '../types/projects'

import { resolveEditorLanguage } from '../types/workspace'

import type {
  WorkspaceNode,
} from '../types/workspace'

const nodes: WorkspaceNode[] = [
  {
    id: 'main',
    kind: 'file',
    parentId: null,
    name: 'main.py',
    content: '',
  },
  {
    id: 'folder',
    kind: 'folder',
    parentId: null,
    name: 'models',
  },
  {
    id: 'pricing',
    kind: 'file',
    parentId: 'folder',
    name: 'pricing.py',
    content: '',
  },
]

function memoryStorage() {
  const data = new Map<string, string>()

  return {
    getItem: (key: string) =>
      data.get(key) ?? null,

    setItem: (key: string, value: string) => {
      data.set(key, value)
    },

    removeItem: (key: string) => {
      data.delete(key)
    },
  }
}

describe('Named run configurations', () => {

  it('initializes Main once for projects containing root main.py', () => {
    expect(
      normalizeRunSettings(undefined, nodes),
    ).toEqual({
      activeConfigurationId: 'default-main',
      configurations: [
        {
          id: 'default-main',
          name: 'Main',
          entryPointFileId: 'main',
        },
      ],
    })

    expect(
      normalizeRunSettings(undefined, []),
    ).toEqual({
      activeConfigurationId: null,
      configurations: [],
    })
  })

  it('preserves an intentionally empty configuration list', () => {
    const empty = {
      activeConfigurationId: null,
      configurations: [],
    }

    expect(
      normalizeRunSettings(empty, nodes),
    ).toEqual(empty)
  })

  it('supports independent configurations and unique names', () => {
    const main =
      normalizeRunSettings(undefined, nodes)

    const copy = newRunConfiguration(
      main.configurations,
      'main',
      'Main',
    )

    expect(copy.name).toBe('Main 2')
    expect(copy.id).not.toBe('default-main')

    expect(
      validateRunSettings(
        {
          activeConfigurationId: copy.id,
          configurations: [
            ...main.configurations,
            copy,
          ],
        },
        nodes,
      ),
    ).toBeNull()
  })

  it('rejects duplicate names and invalid script targets', () => {
    const settings =
      normalizeRunSettings(undefined, nodes)

    expect(
      validateRunSettings(
        {
          ...settings,
          configurations: [
            ...settings.configurations,
            {
              id: 'duplicate',
              name: ' main ',
              entryPointFileId: 'pricing',
            },
          ],
        },
        nodes,
      ),
    ).toContain('unique')

    expect(
      validateRunSettings(settings, []),
    ).toContain('existing Python script')
  })

  it('preserves file identity when scripts are moved or renamed', () => {
    const settings =
      normalizeRunSettings(undefined, nodes)

    const moved = nodes.map(
      (node) =>
        node.id === 'main'
          ? {
              ...node,
              name: 'experiment.py',
              parentId: 'folder',
            }
          : node,
    )

    expect(
      configurationPath(
        settings.configurations[0],
        moved,
      ),
    ).toBe('models/experiment.py')

    expect(
      resolveRunConfiguration(settings, moved).ok,
    ).toBe(true)
  })

  it('retains invalid references without silently selecting another file', () => {
    const settings =
      normalizeRunSettings(undefined, nodes)

    const remaining = nodes.filter(
      (node) => node.id !== 'main',
    )

    expect(
      normalizeRunSettings(settings, remaining),
    ).toEqual(settings)

    expect(
      resolveRunConfiguration(
        settings,
        remaining,
      ).ok,
    ).toBe(false)

    expect(
      configurationPath(
        settings.configurations[0],
        remaining,
      ),
    ).toBeNull()
  })

  it('recognizes Python and Markdown extensions without case sensitivity', () => {
    for (const name of ['main.py', 'main.PY', 'main.Py']) {
      expect(resolveEditorLanguage(name)).toBe('python')
      expect(isRunnablePythonFile({ id: 'x', kind: 'file', parentId: null, name, content: '' })).toBe(true)
    }
    for (const name of ['README.md', 'README.MD', 'README.Md']) {
      expect(resolveEditorLanguage(name)).toBe('markdown')
    }
    expect(resolveEditorLanguage('main.py.txt')).toBe('plaintext')
    expect(resolveEditorLanguage('requirements.txt')).toBe('plaintext')
  })

  it('does not treat folders or non-Python files as executable scripts', () => {
    expect(isRunnablePythonFile({ id: 'x', kind: 'folder', parentId: null, name: 'folder.PY' })).toBe(false)
    expect(isRunnablePythonFile({ id: 'x', kind: 'file', parentId: null, name: 'README.MD', content: '' })).toBe(false)
  })

  it('allows unrelated edits while retaining an existing broken configuration', () => {
    const previous = normalizeRunSettings(undefined, nodes)
    const remaining = nodes.filter(node => node.id !== 'main')
    const valid = { id: 'pricing-config', name: 'Pricing', entryPointFileId: 'pricing' }
    const next = {
      activeConfigurationId: valid.id,
      configurations: [
        { ...previous.configurations[0], name: 'Old main' },
        valid,
      ],
    }
    expect(validateRunSettings(next, remaining, previous)).toBeNull()
    expect(resolveRunConfiguration(next, remaining).ok).toBe(true)
    expect(resolveRunConfiguration({ ...next, activeConfigurationId: 'default-main' }, remaining).ok).toBe(false)
  })

  it('rejects new or retargeted broken configurations', () => {
    const previous = normalizeRunSettings(undefined, nodes)
    const remaining = nodes.filter(node => node.id !== 'main')
    const copy = { ...previous.configurations[0], id: 'copy', name: 'Copy' }
    expect(validateRunSettings({ ...previous, configurations: [...previous.configurations, copy] }, remaining, previous)).toContain('existing Python script')
    const retargeted = { ...previous, configurations: [{ ...previous.configurations[0], entryPointFileId: 'missing' }] }
    expect(validateRunSettings(retargeted, remaining, previous)).toContain('existing Python script')
  })

  it('allows repair or removal of an existing broken configuration', () => {
    const previous = normalizeRunSettings(undefined, nodes)
    const remaining = nodes.filter(node => node.id !== 'main')
    const repaired = { ...previous, configurations: [{ ...previous.configurations[0], entryPointFileId: 'pricing' }] }
    expect(validateRunSettings(repaired, remaining, previous)).toBeNull()
    expect(resolveRunConfiguration(repaired, remaining).ok).toBe(true)
    expect(validateRunSettings({ activeConfigurationId: null, configurations: [] }, remaining, previous)).toBeNull()
  })

  it('persists configurations independently by project and account', () => {
    const storage = memoryStorage()

    const original = loadProjects(storage, 'a')

    const settings =
      normalizeRunSettings(undefined, nodes)

    saveProjectRunSettings(
      storage,
      'a',
      original[0].id,
      settings,
    )

    expect(
      loadProjects(storage, 'a')[0].executionSettings,
    ).toEqual(settings)

    expect(
      loadProjects(storage, 'b')[0].executionSettings,
    ).toBeUndefined()

    expect(() =>
      saveProjectRunSettings(
        storage,
        'a',
        'missing-project',
        settings,
      ),
    ).toThrow()
  })

  it('copies run configurations independently when duplicating a project', () => {
    const storage = memoryStorage()

    const created = createProject(
      storage,
      'a',
      loadProjects(storage, 'a'),
      'Pricing',
      'blank',
    )

    const source = created[created.length - 1]

    const sourceNodes = readProjectNodes(
      storage,
      'a',
      source,
    )

    const next = createProject(
      storage,
      'a',
      created,
      'Pricing copy',
      'blank',
      sourceNodes,
      source.executionSettings,
    )

    const duplicate = next[next.length - 1]

    expect(
      duplicate.executionSettings,
    ).toEqual(source.executionSettings)

    saveProjectRunSettings(
      storage,
      'a',
      duplicate.id,
      {
        activeConfigurationId: null,
        configurations: [],
      },
    )

    const projects = loadProjects(storage, 'a')

    expect(
      projects.find(
        (project) => project.id === source.id,
      )?.executionSettings,
    ).toEqual(source.executionSettings)

    expect(
      projects.find(
        (project) => project.id === duplicate.id,
      )?.executionSettings?.configurations,
    ).toEqual([])
  })
})

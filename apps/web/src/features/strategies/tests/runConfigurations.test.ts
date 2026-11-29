import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  normalizeRunSettings,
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

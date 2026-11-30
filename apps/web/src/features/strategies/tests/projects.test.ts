
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  catalogKey,
  createProject,
  createTemplate,
  duplicateProjectName,
  duplicateProject,
  renameProject,
  requireProject,
  removeProjectFromCatalog,
  saveProjectRunSettings,
  LEGACY_PROJECT_ID,
  loadProjects,
  readProjectNodes,
  saveProjects,
  validateProjectName,
  workspaceKey,
} from '../types/projects'

import {
  initialWorkspace,
  isValidWorkspace,
} from '../types/workspace'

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

describe('Research projects', () => {
  it('preserves the original workspace key', () => {
    expect(
      workspaceKey('user-1', LEGACY_PROJECT_ID),
    ).toBe('quantdesk.research.v1:user-1')
  })

  it('registers the existing workspace', () => {
    const storage = memoryStorage()

    const projects = loadProjects(
      storage,
      'user-1',
    )

    expect(projects).toHaveLength(1)
    expect(projects[0].id).toBe(LEGACY_PROJECT_ID)
  })

  it('preserves previously saved research files', () => {
    const storage = memoryStorage()

    const nodes = initialWorkspace.map((node) =>
      node.kind === 'file' && node.id === 'main'
        ? { ...node, content: 'print("saved research")' }
        : node,
    )

    storage.setItem(
      workspaceKey('user-1', LEGACY_PROJECT_ID),
      JSON.stringify({ version: 1, nodes }),
    )

    const [project] = loadProjects(storage, 'user-1')

    expect(
      readProjectNodes(storage, 'user-1', project),
    ).toEqual(nodes)
  })

  it('isolates different users', () => {
    expect(
      workspaceKey('user-1', 'project-1'),
    ).not.toBe(
      workspaceKey('user-2', 'project-1'),
    )
  })

  it('isolates different projects', () => {
    expect(
      workspaceKey('user-1', 'project-1'),
    ).not.toBe(
      workspaceKey('user-1', 'project-2'),
    )
  })

  it('rejects duplicate project names', () => {
    const projects = loadProjects(
      memoryStorage(),
      'user-1',
    )

    expect(() =>
      validateProjectName(
        projects,
        'MOMENTUM-RESEARCH',
      ),
    ).toThrow()
  })

  it('provides valid project templates', () => {
    expect(
      isValidWorkspace(createTemplate('blank')),
    ).toBe(true)

    expect(
      isValidWorkspace(createTemplate('momentum')),
    ).toBe(true)

    expect(
      isValidWorkspace(createTemplate('options')),
    ).toBe(true)
  })

  it('creates and persists a new project', () => {
    const storage = memoryStorage()

    const projects = loadProjects(
      storage,
      'user-1',
    )

    const next = createProject(
      storage,
      'user-1',
      projects,
      'options-pricing',
      'options',
    )

    expect(next).toHaveLength(2)

    expect(
      loadProjects(storage, 'user-1'),
    ).toEqual(next)

    expect(
      readProjectNodes(storage, 'user-1', next[1]),
    ).toEqual(createTemplate('options'))
  })

  it('generates a unique duplicate name', () => {
    const projects = loadProjects(
      memoryStorage(),
      'user-1',
    )

    expect(
      duplicateProjectName(
        projects,
        'momentum-research',
      ),
    ).toBe('momentum-research copy')
  })

  it('duplicates workspace contents independently', () => {
    const storage = memoryStorage()

    const projects = loadProjects(
      storage,
      'user-1',
    )

    const nodes = readProjectNodes(
      storage,
      'user-1',
      projects[0],
    )

    const next = createProject(
      storage,
      'user-1',
      projects,
      'momentum copy',
      'momentum',
      nodes,
    )

    expect(
      readProjectNodes(storage, 'user-1', next[1]),
    ).toEqual(nodes)

    expect(
      workspaceKey('user-1', next[1].id),
    ).not.toBe(
      workspaceKey('user-1', projects[0].id),
    )
  })

  it('does not recreate deleted projects', () => {
    const storage = memoryStorage()

    saveProjects(storage, 'user-1', [])

    expect(
      loadProjects(storage, 'user-1'),
    ).toEqual([])
  })

  it('preserves newer metadata during stale catalog creation', () => {
    const storage = memoryStorage()
    const stale = loadProjects(storage, 'a')

    const settings = {
      activeConfigurationId: null,
      configurations: [],
    }

    saveProjectRunSettings(storage, 'a', stale[0].id, settings)

    const next = createProject(
      storage, 'a', stale, 'new project', 'blank',
    )

    expect(next[0].executionSettings).toEqual(settings)
  })

  it('never resurrects a deleted project during stale creation', () => {
    const storage = memoryStorage()
    const stale = loadProjects(storage, 'a')

    removeProjectFromCatalog(storage, 'a', stale[0].id)

    const next = createProject(
      storage, 'a', stale, 'new project', 'blank',
    )

    expect(next).toHaveLength(1)
    expect(next[0].name).toBe('new project')
  })

  it('renames and duplicates using the latest saved configurations', () => {
    const storage = memoryStorage()

    const stale = createProject(
      storage, 'a', loadProjects(storage, 'a'), 'Pricing', 'blank',
    )

    const source = stale[1]

    const settings = {
      activeConfigurationId: 'pricing',
      configurations: [
        {
          id: 'pricing',
          name: 'Pricing',
          entryPointFileId: 'main',
        },
      ],
    }

    saveProjectRunSettings(storage, 'a', source.id, settings)

    const renamed = renameProject(
      storage, 'a', source.id, 'Renamed',
    )

    expect(renamed[1].executionSettings).toEqual(settings)

    const next = duplicateProject(storage, 'a', source.id)

    expect(next[2].name).toBe('Renamed copy')
    expect(next[2].executionSettings).toEqual(settings)

    expect(
      readProjectNodes(storage, 'a', next[2]),
    ).toEqual(
      readProjectNodes(storage, 'a', source),
    )
  })

  it('rejects operations on a deleted project', () => {
    const storage = memoryStorage()
    const [project] = loadProjects(storage, 'a')

    removeProjectFromCatalog(storage, 'a', project.id)

    expect(() =>
      requireProject(storage, 'a', project.id),
    ).toThrow()

    expect(() =>
      renameProject(storage, 'a', project.id, 'New'),
    ).toThrow()

    expect(() =>
      duplicateProject(storage, 'a', project.id),
    ).toThrow()

    expect(() =>
      removeProjectFromCatalog(storage, 'a', project.id),
    ).toThrow()
  })

  it('rejects names introduced after the catalog was loaded', () => {
    const storage = memoryStorage()
    const stale = loadProjects(storage, 'a')

    createProject(
      storage, 'a', stale, 'New project', 'blank',
    )

    expect(() =>
      createProject(
        storage, 'a', stale, 'NEW PROJECT', 'blank',
      ),
    ).toThrow()
  })

  it('rejects invalid project catalogs', () => {
    const storage = memoryStorage()

    storage.setItem(
      catalogKey('user-1'),
      '{"version":1,"projects":null}',
    )

    expect(() =>
      loadProjects(storage, 'user-1'),
    ).toThrow()
  })
})

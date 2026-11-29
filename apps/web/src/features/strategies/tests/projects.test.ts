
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

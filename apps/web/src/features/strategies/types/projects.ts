
import {
  initialWorkspace,
  isValidWorkspace,
} from './workspace'

import type { WorkspaceNode } from './workspace'
import { normalizeRunSettings } from './runConfigurations'
import type { ProjectExecutionSettings } from './runConfigurations'

export const LEGACY_PROJECT_ID = 'momentum'

export type ProjectTemplate =
  | 'blank'
  | 'momentum'
  | 'options'

export type ResearchProject = {
  id: string
  name: string
  template: ProjectTemplate
  executionSettings?: ProjectExecutionSettings
}

type StorageService = Pick<
  Storage,
  'getItem' | 'setItem' | 'removeItem'
>

export const projectTemplates: {
  id: ProjectTemplate
  label: string
  description: string
}[] = [
  {
    id: 'blank',
    label: 'Blank Python project',
    description: 'Start with an empty Python file.',
  },
  {
    id: 'momentum',
    label: 'Equity momentum',
    description: 'Moving-average strategy research.',
  },
  {
    id: 'options',
    label: 'Options research',
    description: 'European option payoff experiments.',
  },
]

export function catalogKey(ownerId: string): string {
  return `quantdesk.research.catalog.v1:${ownerId}`
}

export function workspaceKey(
  ownerId: string,
  projectId: string,
): string {
  const base = `quantdesk.research.v1:${ownerId}`

  return projectId === LEGACY_PROJECT_ID
    ? base
    : `${base}:${projectId}`
}

export function validateProjectName(
  projects: ResearchProject[],
  rawName: string,
  excludeId?: string,
): string {
  const name = rawName.trim()

  if (!name) {
    throw new Error('A project name is required.')
  }

  if (name.length > 80) {
    throw new Error('Project names cannot exceed 80 characters.')
  }

  if (/[\x00-\x1f<>:"/\\|?*]/.test(name)) {
    throw new Error('The project name contains invalid characters.')
  }

  if (
    projects.some(
      (project) =>
        project.id !== excludeId &&
        project.name.toLowerCase() === name.toLowerCase(),
    )
  ) {
    throw new Error('A project with this name already exists.')
  }

  return name
}

export function loadProjects(
  storage: StorageService,
  ownerId: string,
): ResearchProject[] {
  const raw = storage.getItem(catalogKey(ownerId))

  // Register the old workspace without changing its storage.
  if (raw === null) {
    return [
      {
        id: LEGACY_PROJECT_ID,
        name: 'momentum-research',
        template: 'momentum',
      },
    ]
  }

  const parsed = JSON.parse(raw)

  if (
    parsed?.version !== 1 ||
    !Array.isArray(parsed.projects)
  ) {
    throw new Error('Invalid project catalog.')
  }

  const projects = parsed.projects as ResearchProject[]
  const ids = new Set<string>()

  for (const project of projects) {
    if (
      !project ||
      typeof project.id !== 'string' ||
      !/^[a-zA-Z0-9-]+$/.test(project.id) ||
      typeof project.name !== 'string' ||
      !projectTemplates.some(
        (template) => template.id === project.template,
      ) ||
      ids.has(project.id)
    ) {
      throw new Error('Invalid project metadata.')
    }

    validateProjectName(
      projects,
      project.name,
      project.id,
    )

    ids.add(project.id)
  }

  return projects
}

export function saveProjects(
  storage: StorageService,
  ownerId: string,
  projects: ResearchProject[],
) {
  storage.setItem(
    catalogKey(ownerId),
    JSON.stringify({
      version: 1,
      projects,
    }),
  )
}

export function createTemplate(
  template: ProjectTemplate,
): WorkspaceNode[] {
  if (template === 'momentum') {
    return initialWorkspace.map((node) => ({ ...node }))
  }

  if (template === 'options') {
    return [
      {
        id: 'main',
        parentId: null,
        kind: 'file',
        name: 'main.py',
        content: `import numpy as np


def call_payoff(spot, strike):
    return np.maximum(spot - strike, 0)


def put_payoff(spot, strike):
    return np.maximum(strike - spot, 0)


spots = np.linspace(50, 150, 101)
strike = 100

calls = call_payoff(spots, strike)
puts = put_payoff(spots, strike)
`,
      },
      {
        id: 'requirements',
        parentId: null,
        kind: 'file',
        name: 'requirements.txt',
        content: 'numpy\nmatplotlib\n',
      },
      {
        id: 'readme',
        parentId: null,
        kind: 'file',
        name: 'README.md',
        content: `# Options Research

European call and put payoff at maturity.

These are payoff functions, not option prices.
`,
      },
    ]
  }

  return [
    {
      id: 'main',
      parentId: null,
      kind: 'file',
      name: 'main.py',
      content: '# QuantDesk Research Studio\n\n',
    },
  ]
}

export function readProjectNodes(
  storage: StorageService,
  ownerId: string,
  project: ResearchProject,
): WorkspaceNode[] {
  const raw = storage.getItem(
    workspaceKey(ownerId, project.id),
  )

  if (raw === null) {
    if (project.id === LEGACY_PROJECT_ID) {
      return createTemplate('momentum')
    }

    throw new Error('Saved project files are missing.')
  }

  const parsed = JSON.parse(raw)

  if (
    parsed?.version !== 1 ||
    !isValidWorkspace(parsed.nodes)
  ) {
    throw new Error('Saved project files are invalid.')
  }

  return parsed.nodes
}

export function createProject(
  storage: StorageService,
  ownerId: string,
  _projects: ResearchProject[],
  rawName: string,
  template: ProjectTemplate,
  sourceNodes?: WorkspaceNode[],
  sourceSettings?: ProjectExecutionSettings,
): ResearchProject[] {
  const projects = loadProjects(storage, ownerId)
  const name = validateProjectName(projects, rawName)

  const project: ResearchProject = {
    id: crypto.randomUUID(),
    name,
    template,
  }

  const nodes = sourceNodes ?? createTemplate(template)

  if (!isValidWorkspace(nodes)) {
    throw new Error('Invalid workspace content.')
  }

  project.executionSettings = normalizeRunSettings(sourceSettings, nodes)

  const key = workspaceKey(ownerId, project.id)

  const next = [...projects, project]

  storage.setItem(
    key,
    JSON.stringify({
      version: 1,
      nodes,
      savedAt: new Date().toISOString(),
    }),
  )

  try {
    saveProjects(storage, ownerId, next)
  } catch (error) {
    // Do not leave a half-created project in the catalog.
    try {
      storage.removeItem(key)
    } catch {
      // Best-effort cleanup of the unregistered workspace.
    }

    throw error
  }

  return next
}

export function requireProject(
  storage: StorageService,
  ownerId: string,
  projectId: string,
): ResearchProject {
  const project = loadProjects(storage, ownerId).find(
    (item) => item.id === projectId,
  )

  if (!project) throw new Error('Project no longer exists.')

  return project
}

export function renameProject(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  rawName: string,
): ResearchProject[] {
  const projects = loadProjects(storage, ownerId)

  if (!projects.some((item) => item.id === projectId)) {
    throw new Error('Project no longer exists.')
  }

  const name = validateProjectName(projects, rawName, projectId)

  const next = projects.map((item) =>
    item.id === projectId ? { ...item, name } : item,
  )

  saveProjects(storage, ownerId, next)

  return next
}

export function duplicateProject(
  storage: StorageService,
  ownerId: string,
  projectId: string,
): ResearchProject[] {
  const projects = loadProjects(storage, ownerId)

  const source = projects.find(
    (item) => item.id === projectId,
  )

  if (!source) throw new Error('Project no longer exists.')

  return createProject(
    storage,
    ownerId,
    projects,
    duplicateProjectName(projects, source.name),
    source.template,
    readProjectNodes(storage, ownerId, source),
    source.executionSettings,
  )
}

export function removeProjectFromCatalog(
  storage: StorageService,
  ownerId: string,
  projectId: string,
): ResearchProject[] {
  const projects = loadProjects(storage, ownerId)

  if (!projects.some((item) => item.id === projectId)) {
    throw new Error('Project no longer exists.')
  }

  const next = projects.filter(
    (item) => item.id !== projectId,
  )

  saveProjects(storage, ownerId, next)

  return next
}

export function duplicateProjectName(
  projects: ResearchProject[],
  name: string,
): string {
  for (let index = 1; ; index++) {
    const suffix =
      index === 1 ? ' copy' : ` copy ${index}`

    const candidate =
      name.slice(0, 80 - suffix.length) + suffix

    if (
      !projects.some(
        (project) =>
          project.name.toLowerCase() === candidate.toLowerCase(),
      )
    ) {
      return candidate
    }
  }
}

export function saveProjectRunSettings(
  storage: StorageService,
  ownerId: string,
  projectId: string,
  settings: ProjectExecutionSettings,
  initializeOnly = false,
): ProjectExecutionSettings {
  const projects = loadProjects(storage, ownerId)

  const project = projects.find(
    (item) => item.id === projectId,
  )

  if (!project) {
    throw new Error('Project no longer exists.')
  }

  if (
    initializeOnly &&
    project.executionSettings !== undefined
  ) {
    return normalizeRunSettings(
      project.executionSettings,
      [],
    )
  }

  saveProjects(
    storage,
    ownerId,
    projects.map(
      (item) =>
        item.id === projectId
          ? { ...item, executionSettings: settings }
          : item,
    ),
  )

  return settings
}

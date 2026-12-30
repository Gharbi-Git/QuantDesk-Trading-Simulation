import { useState } from 'react'
import type { FormEvent } from 'react'

import {
  ArrowLeft,
  ArrowRight,
  Copy,
  FolderOpen,
  Pencil,
  Plus,
  Search,
  Trash2,
  X,
} from 'lucide-react'

import {
  getProjectActivity,
  sortRecentProjects,
  removeProjectSession,
} from '../../types/session'

import {
  createProject,
  duplicateProject,
  renameProject,
  requireProject,
  removeProjectFromCatalog,
  loadProjects,
  projectTemplates,
  readProjectNodes,
  workspaceKey,
} from '../../types/projects'

import {
  ServerProjectCatalogPanel,
} from './ServerProjectCatalogPanel'

import type {
  ProjectTemplate,
  ResearchProject,
} from '../../types/projects'

import type {
  ResearchProjectResponse,
} from '../../api/researchContracts'

import './project-manager.css'

// ============================================================
// 1. Storage-specific navigation callbacks
// ============================================================

type Props = {
  ownerId: string
  onOpen: (project: ResearchProject) => void
  onOpenServer: (project: ResearchProjectResponse) => void
  onExit: () => void
}

type Draft =
  | { mode: 'create' }
  | { mode: 'rename'; id: string }

function formatActivityDate(
  value: string | null,
): string {
  if (!value) {
    return '—'
  }

  return new Intl.DateTimeFormat(undefined, {
    dateStyle: 'medium',
    timeStyle: 'short',
  }).format(new Date(value))
}

function errorMessage(error: unknown): string {
  return error instanceof Error
    ? error.message
    : 'The operation could not be completed.'
}

function initialize(ownerId: string) {
  try {
    return {
      projects: loadProjects(localStorage, ownerId),
      error: '',
    }
  } catch (error) {
    return {
      projects: [],
      error: errorMessage(error),
    }
  }
}

// ============================================================
// 2. Project management dashboard
// ============================================================

export function ProjectManager({
  ownerId,
  onOpen,
  onOpenServer,
  onExit,
}: Props) {
  const [initial] =
    useState(() => initialize(ownerId))

  const [projects, setProjects] =
    useState(initial.projects)

  const [query, setQuery] = useState('')
  const [error, setError] = useState(initial.error)

  const [draft, setDraft] =
    useState<Draft | null>(null)

  const [name, setName] = useState('')

  const [template, setTemplate] =
    useState<ProjectTemplate>('blank')

  const blocked = Boolean(initial.error)

  const orderedProjects = blocked
    ? []
    : sortRecentProjects(
        projects,
        localStorage,
        ownerId,
      )

  const projectActivity = new Map(
    orderedProjects.map((project) => [
      project.id,
      getProjectActivity(
        localStorage,
        ownerId,
        project.id,
      ),
    ]),
  )

  const resumeProject = orderedProjects.find(
    (project) =>
      projectActivity.get(project.id)?.lastOpenedAt,
  )

  const filteredProjects =
    orderedProjects.filter((project) =>
      project.name
        .toLowerCase()
        .includes(query.trim().toLowerCase()),
    )

  // ==========================================================
  // 3. Existing local project management
  // ==========================================================

  function beginCreate(): void {
    setError('')
    setName('')
    setTemplate('blank')
    setDraft({ mode: 'create' })
  }

  function beginRename(
    project: ResearchProject,
  ): void {
    setError('')
    setName(project.name)

    setDraft({
      mode: 'rename',
      id: project.id,
    })
  }

  function cancelDraft(): void {
    setDraft(null)
    setError('')
  }

  function submit(event: FormEvent): void {
    event.preventDefault()

    if (!draft || blocked) {
      return
    }

    try {
      if (draft.mode === 'create') {
        const next = createProject(
          localStorage,
          ownerId,
          projects,
          name,
          template,
        )

        setProjects(next)
        setDraft(null)
        setError('')

        onOpen(next[next.length - 1])
      } else {
        setProjects(
          renameProject(
            localStorage,
            ownerId,
            draft.id,
            name,
          ),
        )

        cancelDraft()
      }
    } catch (exception) {
      setError(errorMessage(exception))
    }
  }

  function open(project: ResearchProject): void {
    try {
      const latest = requireProject(
        localStorage,
        ownerId,
        project.id,
      )

      // Validate local source before mounting Monaco.
      readProjectNodes(
        localStorage,
        ownerId,
        latest,
      )

      setError('')
      onOpen(latest)
    } catch (exception) {
      setError(errorMessage(exception))
    }
  }

  function duplicate(
    project: ResearchProject,
  ): void {
    if (blocked) {
      return
    }

    try {
      const next = duplicateProject(
        localStorage,
        ownerId,
        project.id,
      )

      setProjects(next)
      setError('')
    } catch (exception) {
      setError(errorMessage(exception))
    }
  }

  function remove(project: ResearchProject): void {
    if (blocked) {
      return
    }

    if (
      !window.confirm(
        `Permanently delete "${project.name}" and all its files?`,
      )
    ) {
      return
    }

    try {
      setProjects(
        removeProjectFromCatalog(
          localStorage,
          ownerId,
          project.id,
        ),
      )

      setDraft(null)
      setError('')
    } catch (exception) {
      setError(errorMessage(exception))
      return
    }

    try {
      localStorage.removeItem(
        workspaceKey(ownerId, project.id),
      )

      removeProjectSession(
        localStorage,
        ownerId,
        project.id,
      )
    } catch {
      setError(
        'Project removed from the catalog, but some local data could not be cleared.',
      )
    }
  }

  // ==========================================================
  // 4. Dashboard presentation
  // ==========================================================

  return (
    <div className="research-studio">
      <header className="rs-titlebar">
        <button
          className="rs-back-button"
          onClick={onExit}
        >
          <ArrowLeft size={16} />
          QuantDesk
        </button>

        <span className="rs-title-divider" />
        <span className="rs-title">
          Research Studio
        </span>
      </header>

      <main className="rp-main">
        <div className="rp-content">

          {/* Server-backed research projects */}

          <ServerProjectCatalogPanel
            key={ownerId}
            onOpen={onOpenServer}
          />

          <hr
            style={{
              margin: '32px 0',
              border: 0,
              borderTop: '1px solid currentColor',
              opacity: 0.15,
            }}
          />

          {/* Existing browser-backed projects */}

          <section aria-label="Local research projects">
            <div className="rp-heading">
              <div>
                <h1>Local research projects</h1>

                <p>
                  Existing workspaces saved in this browser.
                  Local projects have not been migrated.
                </p>
              </div>

              <button
                type="button"
                className="rp-primary"
                onClick={beginCreate}
                disabled={blocked}
              >
                <Plus size={17} />
                New local project
              </button>
            </div>

            {resumeProject && (
              <div className="rp-resume">
                <div className="rp-resume-details">
                  <FolderOpen size={22} />

                  <div>
                    <span className="rp-resume-label">
                      Last opened local project
                    </span>

                    <strong>{resumeProject.name}</strong>
                  </div>
                </div>

                <button
                  type="button"
                  className="rp-secondary"
                  onClick={() => open(resumeProject)}
                >
                  Resume workspace
                  <ArrowRight size={15} />
                </button>
              </div>
            )}

            {draft && (
              <form
                className="rp-form"
                onSubmit={submit}
                onKeyDown={(event) => {
                  if (event.key === 'Escape') {
                    cancelDraft()
                  }
                }}
              >
                <div className="rp-form-heading">
                  <strong>
                    {draft.mode === 'create'
                      ? 'Create a local research project'
                      : 'Rename local project'}
                  </strong>

                  <button
                    type="button"
                    onClick={cancelDraft}
                    aria-label="Cancel"
                  >
                    <X size={17} />
                  </button>
                </div>

                <label>
                  Project name

                  <input
                    autoFocus
                    value={name}
                    maxLength={80}
                    required
                    placeholder="e.g. options-pricing"
                    onChange={(event) =>
                      setName(event.target.value)
                    }
                  />
                </label>

                {draft.mode === 'create' && (
                  <label>
                    Project template

                    <select
                      value={template}
                      onChange={(event) =>
                        setTemplate(
                          event.target.value as ProjectTemplate,
                        )
                      }
                    >
                      {projectTemplates.map((item) => (
                        <option
                          value={item.id}
                          key={item.id}
                        >
                          {item.label}
                        </option>
                      ))}
                    </select>

                    <small>
                      {
                        projectTemplates.find(
                          (item) => item.id === template,
                        )?.description
                      }
                    </small>
                  </label>
                )}

                <div className="rp-form-actions">
                  <button
                    type="button"
                    className="rp-secondary"
                    onClick={cancelDraft}
                  >
                    Cancel
                  </button>

                  <button
                    type="submit"
                    className="rp-primary"
                  >
                    {draft.mode === 'create'
                      ? 'Create project'
                      : 'Save name'}
                  </button>
                </div>
              </form>
            )}

            {error && (
              <div className="rp-error" role="alert">
                {error}
              </div>
            )}

            <div className="rp-list-toolbar">
              <div className="rp-search">
                <Search size={16} />

                <input
                  value={query}
                  placeholder="Search local projects"
                  aria-label="Search local projects"
                  onChange={(event) =>
                    setQuery(event.target.value)
                  }
                />

                {query && (
                  <button
                    type="button"
                    onClick={() => setQuery('')}
                    aria-label="Clear project search"
                  >
                    <X size={14} />
                  </button>
                )}
              </div>

              <span>
                {filteredProjects.length}{' '}
                {filteredProjects.length === 1
                  ? 'project'
                  : 'projects'}
              </span>
            </div>

            <div className="rp-table-container">
              <table className="rp-table">
                <thead>
                  <tr>
                    <th scope="col">Name</th>
                    <th scope="col">Template</th>
                    <th scope="col">Last opened</th>
                    <th scope="col">Last saved</th>
                    <th scope="col">Actions</th>
                  </tr>
                </thead>

                <tbody>
                  {filteredProjects.map((project) => (
                    <tr key={project.id}>
                      <td>
                        <button
                          type="button"
                          className="rp-project-link"
                          onClick={() => open(project)}
                        >
                          <FolderOpen size={20} />
                          <span>{project.name}</span>
                        </button>
                      </td>

                      <td>
                        {
                          projectTemplates.find(
                            (item) => item.id === project.template,
                          )?.label
                        }
                      </td>

                      <td className="rp-date">
                        {formatActivityDate(
                          projectActivity.get(project.id)
                            ?.lastOpenedAt ?? null,
                        )}
                      </td>

                      <td className="rp-date">
                        {formatActivityDate(
                          projectActivity.get(project.id)
                            ?.lastModifiedAt ?? null,
                        )}
                      </td>

                      <td>
                        <div className="rp-row-actions">
                          <button
                            type="button"
                            className="rp-open"
                            onClick={() => open(project)}
                          >
                            Open
                            <ArrowRight size={14} />
                          </button>

                          <button
                            type="button"
                            onClick={() => beginRename(project)}
                            title="Rename local project"
                            aria-label={`Rename ${project.name}`}
                          >
                            <Pencil size={15} />
                          </button>

                          <button
                            type="button"
                            onClick={() => duplicate(project)}
                            title="Duplicate local project"
                            aria-label={`Duplicate ${project.name}`}
                          >
                            <Copy size={15} />
                          </button>

                          <button
                            type="button"
                            className="rp-delete"
                            onClick={() => remove(project)}
                            title="Delete local project"
                            aria-label={`Delete ${project.name}`}
                          >
                            <Trash2 size={15} />
                          </button>
                        </div>
                      </td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>

            {filteredProjects.length === 0 && !blocked && (
              <div className="rp-empty">
                <FolderOpen size={38} strokeWidth={1.2} />

                <p>
                  {query
                    ? 'No matching local research projects.'
                    : 'No local research projects yet.'}
                </p>
              </div>
            )}
          </section>
        </div>
      </main>

      <footer className="rs-statusbar">
        <div className="rs-status-group">
          <span className="rs-status-dot" />
          <span>Server and local storage</span>
        </div>

        <span>QuantDesk Research Studio</span>
      </footer>
    </div>
  )
}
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

import type {
  ProjectTemplate,
  ResearchProject,
} from '../../types/projects'

import {
  ServerProjectCatalogPanel,
} from './ServerProjectCatalogPanel'

import './project-manager.css'

type Props = {
  ownerId: string
  onOpen: (project: ResearchProject) => void
  onExit: () => void
}

type Draft =
  | { mode: 'create' }
  | { mode: 'rename'; id: string }

function formatActivityDate(
  value: string | null,
): string {
  if (!value) return '—'

  return new Intl.DateTimeFormat(
    undefined,
    {
      dateStyle: 'medium',
      timeStyle: 'short',
    },
  ).format(new Date(value))
}

function errorMessage(error: unknown): string {
  return error instanceof Error
    ? error.message
    : 'The operation could not be completed.'
}

function initialize(ownerId: string) {
  try {
    return {
      projects: loadProjects(
        localStorage,
        ownerId,
      ),
      error: '',
    }
  } catch (error) {
    return {
      projects: [],
      error: errorMessage(error),
    }
  }
}

export function ProjectManager({
  ownerId,
  onOpen,
  onExit,
}: Props) {
  const [initial] = useState(
    () => initialize(ownerId),
  )

  const [projects, setProjects] =
    useState(initial.projects)

  const [query, setQuery] =
    useState('')

  const [error, setError] =
    useState(initial.error)

  const [draft, setDraft] =
    useState<Draft | null>(null)

  const [name, setName] =
    useState('')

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
    orderedProjects.map(
      (project) => [
        project.id,

        getProjectActivity(
          localStorage,
          ownerId,
          project.id,
        ),
      ],
    ),
  )

  const resumeProject =
    orderedProjects.find(
      (project) =>
        projectActivity
          .get(project.id)
          ?.lastOpenedAt,
    )

  const filteredProjects =
    orderedProjects.filter(
      (project) =>
        project.name.toLowerCase().includes(
          query.trim().toLowerCase(),
        ),
    )

  // ==========================================================
  // Existing local project operations
  // ==========================================================

  function beginCreate() {
    setError('')
    setName('')
    setTemplate('blank')

    setDraft({
      mode: 'create',
    })
  }

  function beginRename(
    project: ResearchProject,
  ) {
    setError('')
    setName(project.name)

    setDraft({
      mode: 'rename',
      id: project.id,
    })
  }

  function cancelDraft() {
    setDraft(null)
    setError('')
  }

  function submit(event: FormEvent) {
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
      setError(
        errorMessage(exception),
      )
    }
  }

  function open(project: ResearchProject) {
    try {
      const latest = requireProject(
        localStorage,
        ownerId,
        project.id,
      )

      // Validate stored files before mounting
      // the existing local editor.
      readProjectNodes(
        localStorage,
        ownerId,
        latest,
      )

      setError('')

      onOpen(latest)
    } catch (exception) {
      setError(
        errorMessage(exception),
      )
    }
  }

  function duplicate(
    project: ResearchProject,
  ) {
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
      setError(
        errorMessage(exception),
      )
    }
  }

  function remove(project: ResearchProject) {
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
      setError(
        errorMessage(exception),
      )

      return
    }

    try {
      localStorage.removeItem(
        workspaceKey(
          ownerId,
          project.id,
        ),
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
  // Dashboard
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

          {/* ================================================
              Server-backed project catalog

              This component does not use localStorage.
              Server projects cannot yet open in the local
              workbench.
              ================================================ */}

          <ServerProjectCatalogPanel
            key={ownerId}
          />

          <hr
            style={{
              border: 0,
              borderTop: '1px solid var(--rs-border)',
              margin: '36px 0',
            }}
          />

          {/* ================================================
              Existing local research projects

              Preserved until workspace integration and
              explicit migration are implemented.
              ================================================ */}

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

                    <strong>
                      {resumeProject.name}
                    </strong>
                  </div>
                </div>

                <button
                  className="rp-secondary"
                  onClick={() =>
                    open(resumeProject)
                  }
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
                    aria-label="Cancel local project form"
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
  setTemplate(event.target.value as ProjectTemplate)
}
                    >
                      {projectTemplates.map(
                        (item) => (
                          <option
                            value={item.id}
                            key={item.id}
                          >
                            {item.label}
                          </option>
                        ),
                      )}
                    </select>

                    <small>
                      {
                        projectTemplates.find(
                          (item) =>
                            item.id === template,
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
                      ? 'Create local project'
                      : 'Save name'}
                  </button>
                </div>
              </form>
            )}

            {error && (
              <div
                className="rp-error"
                role="alert"
              >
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
                    onClick={() => setQuery('')}
                    aria-label="Clear local project search"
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
                  {filteredProjects.map(
                    (project) => (
                      <tr key={project.id}>
                        <td>
                          <button
                            className="rp-project-link"
                            onClick={() =>
                              open(project)
                            }
                          >
                            <FolderOpen size={20} />

                            <span>
                              {project.name}
                            </span>
                          </button>
                        </td>

                        <td>
                          {
                            projectTemplates.find(
                              (item) =>
                                item.id === project.template,
                            )?.label
                          }
                        </td>

                        <td className="rp-date">
                          {formatActivityDate(
                            projectActivity
                              .get(project.id)
                              ?.lastOpenedAt ?? null,
                          )}
                        </td>

                        <td className="rp-date">
                          {formatActivityDate(
                            projectActivity
                              .get(project.id)
                              ?.lastModifiedAt ?? null,
                          )}
                        </td>

                        <td>
                          <div className="rp-row-actions">
                            <button
                              className="rp-open"
                              onClick={() =>
                                open(project)
                              }
                            >
                              Open
                              <ArrowRight size={14} />
                            </button>

                            <button
                              onClick={() =>
                                beginRename(project)
                              }
                              title="Rename project"
                              aria-label={`Rename ${project.name}`}
                            >
                              <Pencil size={15} />
                            </button>

                            <button
                              onClick={() =>
                                duplicate(project)
                              }
                              title="Duplicate project"
                              aria-label={`Duplicate ${project.name}`}
                            >
                              <Copy size={15} />
                            </button>

                            <button
                              className="rp-delete"
                              onClick={() =>
                                remove(project)
                              }
                              title="Delete project"
                              aria-label={`Delete ${project.name}`}
                            >
                              <Trash2 size={15} />
                            </button>
                          </div>
                        </td>
                      </tr>
                    ),
                  )}
                </tbody>
              </table>
            </div>

            {filteredProjects.length === 0
              && !blocked
              && (
                <div className="rp-empty">
                  <FolderOpen
                    size={38}
                    strokeWidth={1.2}
                  />

                  <p>
                    {query
                      ? 'No matching local research projects.'
                      : 'No local research projects yet.'}
                  </p>

                  {!query && (
                    <button
                      className="rp-secondary"
                      onClick={beginCreate}
                    >
                      <Plus size={15} />
                      Create your first local project
                    </button>
                  )}
                </div>
              )}
          </section>
        </div>
      </main>

      <footer className="rs-statusbar">
        <div className="rs-status-group">
          <span className="rs-status-dot" />

          <span>
            {projects.length} local projects
          </span>

          <span>
            Server and local storage
          </span>
        </div>

        <span>
          QuantDesk Research Studio
        </span>
      </footer>
    </div>
  )
}
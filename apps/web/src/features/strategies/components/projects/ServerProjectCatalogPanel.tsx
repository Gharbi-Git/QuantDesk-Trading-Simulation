import { useState } from 'react'
import type { FormEvent } from 'react'

import {
  ArrowRight,
  Database,
  FolderOpen,
  Pencil,
  Plus,
  RefreshCw,
  Search,
  Trash2,
  X,
} from 'lucide-react'

import {
  useServerResearchProjects,
} from '../../hooks/useServerResearchProjects'

import type {
  ResearchBlueprintIdentifier,
  ResearchProjectResponse,
} from '../../api/researchContracts'

import type {
  ResearchProjectIdentity,
} from '../../api/researchProjectCatalog'

type Props = {
  onOpen: (project: ResearchProjectResponse) => void
}

// Temporary catalog until Phase 5.7.
const BLUEPRINT_OPTIONS: ReadonlyArray<{
  id: ResearchBlueprintIdentifier
  label: string
  version: string
}> = [
  {
    id: 'blank',
    label: 'Blank Workspace',
    version: '1.0',
  },
  {
    id: 'exploratory',
    label: 'Exploratory Research',
    version: '1.0',
  },
  {
    id: 'modular',
    label: 'Modular Research',
    version: '1.0',
  },
  {
    id: 'experiment',
    label: 'Experiment',
    version: '1.0',
  },
  {
    id: 'pipeline',
    label: 'Pipeline',
    version: '1.0',
  },
]

type ProjectDraft =
  | { mode: 'create' }
  | {
      mode: 'rename'
      identity: ResearchProjectIdentity
    }

function templateLabel(template: string): string {
  return (
    BLUEPRINT_OPTIONS.find(
      (option) => option.id === template,
    )?.label
    ?? (
      template === 'momentum'
        ? 'Momentum'
        : template === 'options'
          ? 'Options'
          : template
    )
  )
}

function formatDate(value: string): string {
  return new Intl.DateTimeFormat(undefined, {
    dateStyle: 'medium',
    timeStyle: 'short',
  }).format(new Date(value))
}

export function ServerProjectCatalogPanel({
  onOpen,
}: Props) {
  const catalog = useServerResearchProjects()

  const [query, setQuery] = useState('')
  const [draft, setDraft] =
    useState<ProjectDraft | null>(null)

  const [name, setName] = useState('')

  const [template, setTemplate] =
    useState<ResearchBlueprintIdentifier>('blank')

  const selectedBlueprint =
    BLUEPRINT_OPTIONS.find(
      (option) => option.id === template,
    )

  const normalizedQuery =
    query.trim().toLowerCase()

  const filteredProjects =
    catalog.projects.filter((project) =>
      project.name
        .toLowerCase()
        .includes(normalizedQuery),
    )

  const canOpen =
    catalog.status === 'ready'
    && !catalog.busy
    && !catalog.requiresRefresh
    && draft === null

  // ----------------------------------------------------------
  // Open a server-backed workspace
  // ----------------------------------------------------------

  function open(project: ResearchProjectResponse): void {
    if (!canOpen) {
      return
    }

    // Resolve against the current authoritative catalog.
    const current = catalog.projects.find(
      (item) => item.id === project.id,
    )

    if (!current) {
      return
    }

    onOpen(current)
  }

  // ----------------------------------------------------------
  // Form lifecycle
  // ----------------------------------------------------------

  function beginCreate(): void {
    if (!catalog.canMutate) {
      return
    }

    catalog.clearError()
    setName('')
    setTemplate('blank')
    setDraft({ mode: 'create' })
  }

  function beginRename(
    project: ResearchProjectResponse,
  ): void {
    if (!catalog.canMutate) {
      return
    }

    catalog.clearError()
    setName(project.name)

    setDraft({
      mode: 'rename',
      identity: {
        id: project.id,
        version: project.version,
      },
    })
  }

  function cancelDraft(): void {
    if (catalog.busy) {
      return
    }

    setDraft(null)
    catalog.clearError()
  }

  // ----------------------------------------------------------
  // Create and rename
  // ----------------------------------------------------------

  async function submit(
    event: FormEvent<HTMLFormElement>,
  ): Promise<void> {
    event.preventDefault()

    if (
      !draft
      || !catalog.canMutate
      || !name.trim()
    ) {
      return
    }

    let succeeded: boolean

    if (draft.mode === 'create') {
      if (!selectedBlueprint) {
        return
      }

      succeeded = await catalog.create({
        name: name.trim(),
        template: selectedBlueprint.id,
        blueprintVersion: selectedBlueprint.version,
      })
    } else {
      succeeded = await catalog.rename(
        draft.identity,
        name.trim(),
      )
    }

    if (succeeded) {
      setDraft(null)
    }
  }

  function refresh(): void {
    if (catalog.busy) {
      return
    }

    setDraft(null)
    void catalog.refresh()
  }

  async function remove(
    project: ResearchProjectResponse,
  ): Promise<void> {
    if (!catalog.canMutate) {
      return
    }

    if (
      !window.confirm(
        `Delete server project "${project.name}"?`,
      )
    ) {
      return
    }

    await catalog.remove({
      id: project.id,
      version: project.version,
    })
  }

  // ----------------------------------------------------------
  // Dashboard presentation
  // ----------------------------------------------------------

  return (
    <section
      aria-label="Server-backed research projects"
      aria-busy={catalog.busy}
    >
      <div className="rp-heading">
        <div>
          <h1>Server research projects</h1>

          <p>
            <Database size={14} />
            {' '}
            Persistent projects stored in PostgreSQL.
          </p>
        </div>

        <div className="rp-form-actions">
          <button
            type="button"
            className="rp-secondary"
            onClick={refresh}
            disabled={catalog.busy}
          >
            <RefreshCw size={15} />
            Refresh
          </button>

          <button
            type="button"
            className="rp-primary"
            onClick={beginCreate}
            disabled={
              !catalog.canMutate
              || draft !== null
            }
          >
            <Plus size={17} />
            New server project
          </button>
        </div>
      </div>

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
                ? 'Create a server research project'
                : 'Rename server project'}
            </strong>

            <button
              type="button"
              aria-label="Cancel server project form"
              onClick={cancelDraft}
              disabled={catalog.busy}
            >
              <X size={17} />
            </button>
          </div>

          <label>
            Project name

            <input
              autoFocus
              required
              maxLength={80}
              value={name}
              disabled={
                catalog.busy
                || catalog.requiresRefresh
              }
              placeholder="e.g. volatility-research"
              onChange={(event) =>
                setName(event.target.value)
              }
            />
          </label>

          {draft.mode === 'create' && (
            <label>
              Research blueprint

              <select
                value={template}
                disabled={
                  catalog.busy
                  || catalog.requiresRefresh
                }
                onChange={(event) =>
                  setTemplate(
                    event.target.value as ResearchBlueprintIdentifier,
                  )
                }
              >
                {BLUEPRINT_OPTIONS.map((option) => (
                  <option
                    key={option.id}
                    value={option.id}
                  >
                    {option.label}
                  </option>
                ))}
              </select>

              {selectedBlueprint && (
                <small>
                  Blueprint version: {selectedBlueprint.version}
                </small>
              )}

              <small>
                The backend creates the initial
                workspace and its first revision.
              </small>
            </label>
          )}

          <div className="rp-form-actions">
            <button
              type="button"
              className="rp-secondary"
              onClick={cancelDraft}
              disabled={catalog.busy}
            >
              Cancel
            </button>

            <button
              type="submit"
              className="rp-primary"
              disabled={
                !catalog.canMutate
                || !name.trim()
                || (
                  draft.mode === 'create'
                  && !selectedBlueprint
                )
              }
            >
              {catalog.status === 'mutating'
                ? 'Saving...'
                : draft.mode === 'create'
                  ? 'Create project'
                  : 'Save name'}
            </button>
          </div>
        </form>
      )}

      {catalog.error && (
        <div className="rp-error" role="alert">
          <strong>{catalog.error.message}</strong>

          {catalog.requiresRefresh && (
            <p>
              Refresh the server catalog before
              submitting another operation.
              If a mutation was interrupted,
              it may already have been committed.
            </p>
          )}

          {catalog.error.status === 401 && (
            <p>
              Your session may have expired.
              Sign in again if necessary.
            </p>
          )}
        </div>
      )}

      {(
        catalog.status === 'loading'
        || catalog.status === 'idle'
      ) && (
        <p role="status">
          Loading server research projects...
        </p>
      )}

      {catalog.status === 'mutating' && (
        <p role="status">
          Processing server project operation...
        </p>
      )}

      <div className="rp-list-toolbar">
        <div className="rp-search">
          <Search size={16} />

          <input
            value={query}
            placeholder="Search server projects"
            aria-label="Search server projects"
            onChange={(event) =>
              setQuery(event.target.value)
            }
          />

          {query && (
            <button
              type="button"
              onClick={() => setQuery('')}
              aria-label="Clear server project search"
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
              <th scope="col">Blueprint</th>
              <th scope="col">Revision</th>
              <th scope="col">Last updated</th>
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
                    disabled={!canOpen}
                    onClick={() => open(project)}
                    title="Open server workspace"
                  >
                    <FolderOpen size={20} />
                    <span>{project.name}</span>
                  </button>
                </td>

                <td>
                  {templateLabel(project.template)}

                  {project.blueprintVersion && (
                    <small>
                      {' '}
                      v{project.blueprintVersion}
                    </small>
                  )}
                </td>

                <td>
                  {project.currentRevisionNumber === 0
                    ? '—'
                    : `#${project.currentRevisionNumber}`}
                </td>

                <td className="rp-date">
                  {formatDate(project.updatedAtUtc)}
                </td>

                <td>
                  <div className="rp-row-actions">
                    <button
                      type="button"
                      className="rp-open"
                      disabled={!canOpen}
                      onClick={() => open(project)}
                    >
                      Open
                      <ArrowRight size={14} />
                    </button>

                    <button
                      type="button"
                      onClick={() => beginRename(project)}
                      disabled={
                        !catalog.canMutate
                        || draft !== null
                      }
                      title="Rename server project"
                      aria-label={`Rename server project ${project.name}`}
                    >
                      <Pencil size={15} />
                    </button>

                    <button
                      type="button"
                      className="rp-delete"
                      onClick={() => {
                        void remove(project)
                      }}
                      disabled={
                        !catalog.canMutate
                        || draft !== null
                      }
                      title="Delete server project"
                      aria-label={`Delete server project ${project.name}`}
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

      {catalog.status === 'ready'
        && filteredProjects.length === 0
        && (
          <div className="rp-empty">
            <Database size={36} strokeWidth={1.2} />

            <p>
              {normalizedQuery
                ? 'No matching server projects.'
                : 'No server research projects yet.'}
            </p>
          </div>
        )}

      <p>
        Server workspace source is saved as immutable
        revisions. Project duplication and revision history
        will be integrated in subsequent checkpoints.
      </p>
    </section>
  )
}
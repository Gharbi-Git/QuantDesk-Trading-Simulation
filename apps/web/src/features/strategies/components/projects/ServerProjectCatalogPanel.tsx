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

import {
  useResearchBlueprintCatalog,
} from '../../hooks/useResearchBlueprintCatalog'

import {
  ResearchBlueprintSelector,
} from './ResearchBlueprintSelector'

import type {
  ResearchProjectResponse,
} from '../../api/researchContracts'

import type {
  ResearchProjectIdentity,
} from '../../api/researchProjectCatalog'

// ============================================================
// 1. Component contracts
// ============================================================

type Props = {
  onOpen: (project: ResearchProjectResponse) => void
}

type ProjectDraft =
  | {
      mode: 'create'
    }
  | {
      mode: 'rename'
      identity: ResearchProjectIdentity
    }

// ============================================================
// 2. Historical project presentation
// ============================================================

/**
 * Display labels for existing projects.
 *
 * These labels are only presentation fallbacks.
 * They do not control project creation or determine
 * the available blueprint versions.
 *
 * The backend catalog is authoritative for all
 * new research architecture selections.
 */
function templateLabel(
  template: string,
): string {
  switch (template) {
    case 'blank':
      return 'Blank Workspace'

    case 'exploratory':
      return 'Exploratory Research'

    case 'modular':
      return 'Modular Quantitative Research'

    case 'experiment':
      return 'Experiment-Driven Research'

    case 'pipeline':
      return 'Research Pipeline'

    case 'momentum':
      return 'Momentum'

    case 'options':
      return 'Options'

    default:
      return template
  }
}

function formatDate(
  value: string,
): string {
  return new Intl.DateTimeFormat(
    undefined,
    {
      dateStyle: 'medium',

      timeStyle: 'short',
    },
  ).format(new Date(value))
}

// ============================================================
// 3. Server project catalog
// ============================================================

export function ServerProjectCatalogPanel({
  onOpen,
}: Props) {
  const catalog =
    useServerResearchProjects()

  // ----------------------------------------------------------
  // Dashboard and form state
  // ----------------------------------------------------------

  const [query, setQuery] =
    useState('')

  const [draft, setDraft] =
    useState<ProjectDraft | null>(null)

  const [name, setName] =
    useState('')

  // ----------------------------------------------------------
  // Authoritative research architecture catalog
  // ----------------------------------------------------------

  const blueprints =
    useResearchBlueprintCatalog(
      draft?.mode === 'create',
    )

  const selectedBlueprint =
    blueprints.selectedBlueprint

  // ==========================================================
  // 4. Derived dashboard state
  // ==========================================================

  const normalizedQuery =
    query.trim().toLowerCase()

  const filteredProjects =
    catalog.projects.filter(
      (project) =>
        project.name
          .toLowerCase()
          .includes(normalizedQuery),
    )

  const canOpen =
    catalog.status === 'ready'
    && !catalog.busy
    && !catalog.requiresRefresh
    && draft === null

  const canSubmit =
    draft !== null
    && catalog.canMutate
    && !catalog.busy
    && !catalog.requiresRefresh
    && name.trim().length > 0
    && (
      draft.mode === 'rename'
      || blueprints.canCreate
    )

  // ==========================================================
  // 5. Open a server-backed workspace
  // ==========================================================

  function open(
    project: ResearchProjectResponse,
  ): void {
    if (!canOpen) {
      return
    }

    // Resolve against the current authoritative
    // server project catalog.

    const current =
      catalog.projects.find(
        (item) =>
          item.id === project.id,
      )

    if (!current) {
      return
    }

    onOpen(current)
  }

  // ==========================================================
  // 6. Form lifecycle
  // ==========================================================

  function beginCreate(): void {
    if (
      !catalog.canMutate
      || catalog.busy
      || catalog.requiresRefresh
      || draft !== null
    ) {
      return
    }

    catalog.clearError()

    setName('')

    // Retrieve the currently available architectures
    // and invalidate any previous blueprint selection.

    blueprints.refresh()

    setDraft({
      mode: 'create',
    })
  }

  function beginRename(
    project: ResearchProjectResponse,
  ): void {
    if (
      !catalog.canMutate
      || catalog.busy
      || catalog.requiresRefresh
      || draft !== null
    ) {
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

    setName('')

    blueprints.clearSelection()

    catalog.clearError()
  }

  // ==========================================================
  // 7. Create and rename
  // ==========================================================

  async function submit(
    event: FormEvent<HTMLFormElement>,
  ): Promise<void> {
    event.preventDefault()

    if (
      !draft
      || !canSubmit
    ) {
      return
    }

    let succeeded: boolean

    // --------------------------------------------------------
    // Create a new server-backed research project
    // --------------------------------------------------------

    if (draft.mode === 'create') {
      if (
        !blueprints.canCreate
        || !selectedBlueprint
      ) {
        return
      }

      // Capture the exact architecture selected by
      // the user before starting the asynchronous
      // project creation operation.

      const identifier =
        selectedBlueprint.identifier

      const blueprintVersion =
        selectedBlueprint.version

      succeeded =
        await catalog.create({
          name: name.trim(),

          template: identifier,

          blueprintVersion,
        })

      // The backend is responsible for:
      //
      // - validating the blueprint identifier
      // - validating the exact blueprint version
      // - creating the research project
      // - generating the initial source structure
      // - persisting the initial workspace revision
      //
      // The frontend does not generate source files.
    } else {
      // ------------------------------------------------------
      // Rename an existing project
      // ------------------------------------------------------

      succeeded =
        await catalog.rename(
          draft.identity,

          name.trim(),
        )
    }

    // --------------------------------------------------------
    // Complete the successful operation
    // --------------------------------------------------------

    if (succeeded) {
      setDraft(null)

      setName('')

      blueprints.clearSelection()
    }
  }

  // ==========================================================
  // 8. Refresh the server project catalog
  // ==========================================================

  function refresh(): void {
    if (catalog.busy) {
      return
    }

    setDraft(null)

    setName('')

    blueprints.clearSelection()

    void catalog.refresh()
  }

  // ==========================================================
  // 9. Delete a server-backed research project
  // ==========================================================

  async function remove(
    project: ResearchProjectResponse,
  ): Promise<void> {
    if (
      !catalog.canMutate
      || catalog.busy
      || catalog.requiresRefresh
      || draft !== null
    ) {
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

  // ==========================================================
  // 10. Dashboard presentation
  // ==========================================================

  return (
    <section
      aria-label="Server-backed research projects"
      aria-busy={catalog.busy}
    >
      {/* ======================================================
          Dashboard heading
          ====================================================== */}

      <div className="rp-heading">
        <div>
          <h1>
            Server research projects
          </h1>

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
              || catalog.busy
              || catalog.requiresRefresh
              || draft !== null
            }
          >
            <Plus size={17} />

            New server project
          </button>
        </div>
      </div>

      {/* ======================================================
          11. Create or rename project form
          ====================================================== */}

      {draft && (
        <form
          className={
            draft.mode === 'create'
              ? 'rp-form rp-blueprint-form'
              : 'rp-form'
          }
          onSubmit={submit}
          onKeyDown={(event) => {
            if (event.key === 'Escape') {
              cancelDraft()
            }
          }}
        >
          {/* Form heading */}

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

          {/* Project name */}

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
              onChange={(event) => {
                setName(
                  event.target.value,
                )
              }}
            />
          </label>

          {/* ==================================================
              12. Dynamic research architecture selector
              ================================================== */}

          {draft.mode === 'create' && (
            <ResearchBlueprintSelector
              catalog={blueprints}
              disabled={
                catalog.busy
                || catalog.requiresRefresh
              }
            />
          )}

          {/* ==================================================
              13. Form actions
              ================================================== */}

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
              disabled={!canSubmit}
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

      {/* ======================================================
          14. Server catalog errors
          ====================================================== */}

      {catalog.error && (
        <div
          className="rp-error"
          role="alert"
        >
          <strong>
            {catalog.error.message}
          </strong>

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

      {/* ======================================================
          15. Catalog operation status
          ====================================================== */}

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

      {/* ======================================================
          16. Project search and count
          ====================================================== */}

      <div className="rp-list-toolbar">
        <div className="rp-search">
          <Search size={16} />

          <input
            value={query}
            placeholder="Search server projects"
            aria-label="Search server projects"
            onChange={(event) => {
              setQuery(
                event.target.value,
              )
            }}
          />

          {query && (
            <button
              type="button"
              onClick={() => {
                setQuery('')
              }}
              aria-label="Clear server project search"
            >
              <X size={14} />
            </button>
          )}
        </div>

        <span>
          {filteredProjects.length}

          {' '}

          {filteredProjects.length === 1
            ? 'project'
            : 'projects'}
        </span>
      </div>

      {/* ======================================================
          17. Server project table
          ====================================================== */}

      <div className="rp-table-container">
        <table className="rp-table">
          <thead>
            <tr>
              <th scope="col">
                Name
              </th>

              <th scope="col">
                Blueprint
              </th>

              <th scope="col">
                Revision
              </th>

              <th scope="col">
                Last updated
              </th>

              <th scope="col">
                Actions
              </th>
            </tr>
          </thead>

          <tbody>
            {filteredProjects.map((project) => (
              <tr key={project.id}>
                {/* Project name */}

                <td>
                  <button
                    type="button"
                    className="rp-project-link"
                    disabled={!canOpen}
                    onClick={() => {
                      open(project)
                    }}
                    title="Open server workspace"
                  >
                    <FolderOpen size={20} />

                    <span>
                      {project.name}
                    </span>
                  </button>
                </td>

                {/* Architecture and provenance */}

                <td>
                  {templateLabel(
                    project.template,
                  )}

                  {project.blueprintVersion && (
                    <small>
                      {' '}

                      v{project.blueprintVersion}
                    </small>
                  )}
                </td>

                {/* Latest committed workspace revision */}

                <td>
                  {project.currentRevisionNumber === 0
                    ? '—'
                    : `#${project.currentRevisionNumber}`}
                </td>

                {/* Last modification date */}

                <td className="rp-date">
                  {formatDate(
                    project.updatedAtUtc,
                  )}
                </td>

                {/* Project actions */}

                <td>
                  <div className="rp-row-actions">
                    {/* Open */}

                    <button
                      type="button"
                      className="rp-open"
                      disabled={!canOpen}
                      onClick={() => {
                        open(project)
                      }}
                    >
                      Open

                      <ArrowRight size={14} />
                    </button>

                    {/* Rename */}

                    <button
                      type="button"
                      onClick={() => {
                        beginRename(project)
                      }}
                      disabled={
                        !catalog.canMutate
                        || catalog.busy
                        || catalog.requiresRefresh
                        || draft !== null
                      }
                      title="Rename server project"
                      aria-label={
                        `Rename server project ${project.name}`
                      }
                    >
                      <Pencil size={15} />
                    </button>

                    {/* Delete */}

                    <button
                      type="button"
                      className="rp-delete"
                      onClick={() => {
                        void remove(project)
                      }}
                      disabled={
                        !catalog.canMutate
                        || catalog.busy
                        || catalog.requiresRefresh
                        || draft !== null
                      }
                      title="Delete server project"
                      aria-label={
                        `Delete server project ${project.name}`
                      }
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

      {/* ======================================================
          18. Empty catalog state
          ====================================================== */}

      {catalog.status === 'ready'
        && filteredProjects.length === 0
        && (
          <div className="rp-empty">
            <Database
              size={36}
              strokeWidth={1.2}
            />

            <p>
              {normalizedQuery
                ? 'No matching server projects.'
                : 'No server research projects yet.'}
            </p>
          </div>
        )}

      {/* ======================================================
          19. Server persistence information
          ====================================================== */}

      <p>
        Server workspace source is saved as immutable
        revisions. Project duplication and revision history
        will be integrated in subsequent checkpoints.
      </p>
    </section>
  )
}
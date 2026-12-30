import {
  CheckCircle2,
  Circle,
  FileCode2,
  FileText,
  Folder,
  FolderTree,
  RefreshCw,
} from 'lucide-react'

import type {
  ResearchBlueprintCatalogState,
} from '../../hooks/useResearchBlueprintCatalog'

import type {
  ResearchBlueprintResponse,
} from '../../api/researchContracts'

import {
  getResearchBlueprintIdentity,
} from '../../api/researchBlueprintCatalog'

import './research-blueprint-selector.css'

// ============================================================
// 1. Component contracts
// ============================================================

type Props = {
  catalog: ResearchBlueprintCatalogState
  disabled?: boolean
}

type PreviewNode =
  ResearchBlueprintResponse['nodes'][number]

// ============================================================
// 2. Blueprint presentation helpers
// ============================================================

function complexityLabel(
  complexity: ResearchBlueprintResponse['complexity'],
): string {
  switch (complexity) {
    case 'unrestricted':
      return 'Unrestricted'

    case 'lightweight':
      return 'Lightweight'

    case 'intermediate':
      return 'Intermediate'

    case 'advanced':
      return 'Advanced'
  }
}

function comparePaths(
  first: PreviewNode,
  second: PreviewNode,
): number {
  const firstParts =
    first.path.split('/')

  const secondParts =
    second.path.split('/')

  const commonLength =
    Math.min(
      firstParts.length,
      secondParts.length,
    )

  for (
    let index = 0;
    index < commonLength;
    index++
  ) {
    const comparison =
      firstParts[index].localeCompare(
        secondParts[index],
      )

    if (comparison !== 0) {
      return comparison
    }
  }

  // Parent folders precede their descendants.

  return (
    firstParts.length
    - secondParts.length
  )
}

// ============================================================
// 3. Blueprint file structure
// ============================================================

function BlueprintStructure({
  blueprint,
}: {
  blueprint: ResearchBlueprintResponse
}) {
  const nodes =
    [...blueprint.nodes].sort(
      comparePaths,
    )

  const fileCount =
    nodes.filter(
      (node) => node.kind === 'file',
    ).length

  const folderCount =
    nodes.filter(
      (node) => node.kind === 'folder',
    ).length

  return (
    <section className="rb-structure">
      <div className="rb-section-heading">
        <FolderTree size={16} />

        <h4>
          Initial workspace structure
        </h4>
      </div>

      <p className="rb-muted">
        {fileCount}{' '}
        {fileCount === 1 ? 'file' : 'files'}

        {' · '}

        {folderCount}{' '}
        {folderCount === 1
          ? 'folder'
          : 'folders'}
      </p>

      <div className="rb-tree">
        {nodes.length === 0 ? (
          <p className="rb-empty-tree">
            Empty workspace. You can create
            your own files and folders after
            opening the project.
          </p>
        ) : (
          <ul
            className="rb-tree-list"
            aria-label="Initial workspace files"
          >
            {nodes.map((node) => {
              const segments =
                node.path.split('/')

              const depth =
                segments.length - 1

              const name =
                segments[segments.length - 1]

              const isEntryPoint =
                node.path
                === blueprint.suggestedEntryPoint

              return (
                <li
                  key={node.path}
                  className="rb-tree-item"
                  title={
                    `${node.path}: ${node.description}`
                  }
                  style={{
                    paddingInlineStart:
                      `${depth * 18 + 10}px`,
                  }}
                >
                  <div className="rb-tree-item-main">
                    {node.kind === 'folder' ? (
                      <Folder
                        size={16}
                        className="rb-folder-icon"
                        aria-hidden="true"
                      />
                    ) : name.toLowerCase().endsWith('.py') ? (
                      <FileCode2
                        size={16}
                        className="rb-python-icon"
                        aria-hidden="true"
                      />
                    ) : (
                      <FileText
                        size={16}
                        aria-hidden="true"
                      />
                    )}

                    <span className="rb-node-name">
                      {name}

                      {node.kind === 'folder'
                        ? '/'
                        : ''}
                    </span>

                    {isEntryPoint && (
                      <span className="rb-entry-label">
                        Entry point
                      </span>
                    )}
                  </div>

                  <small className="rb-node-description">
                    {node.description}
                  </small>
                </li>
              )
            })}
          </ul>
        )}
      </div>
    </section>
  )
}

// ============================================================
// 4. Selected architecture details
// ============================================================

function BlueprintDetails({
  blueprint,
}: {
  blueprint: ResearchBlueprintResponse
}) {
  return (
    <div className="rb-details">
      <div className="rb-details-heading">
        <h3>
          {blueprint.displayName}
        </h3>

        <span className="rb-version">
          v{blueprint.version}
        </span>
      </div>

      <p className="rb-description">
        {blueprint.description}
      </p>

      <div className="rb-metadata">
        <span>
          {complexityLabel(
            blueprint.complexity,
          )}
        </span>

        <span>
          {blueprint.identifier}
        </span>
      </div>

      {/* Recommended applications */}

      <section className="rb-detail-section">
        <h4>
          Recommended applications
        </h4>

        <ul className="rb-application-list">
          {blueprint.recommendedApplications.map(
            (application, index) => (
              <li
                key={`${index}:${application}`}
              >
                {application}
              </li>
            ),
          )}
        </ul>
      </section>

      {/* Research methodology */}

      <section className="rb-detail-section">
        <h4>
          Suggested research methodology
        </h4>

        <ol className="rb-methodology-list">
          {blueprint.methodology.map(
            (step, index) => (
              <li key={`${index}:${step}`}>
                {step}
              </li>
            ),
          )}
        </ol>
      </section>

      {/* Source preview */}

      <BlueprintStructure
        blueprint={blueprint}
      />

      {/* Entry point */}

      <section className="rb-detail-section">
        <h4>
          Suggested entry point
        </h4>

        {blueprint.suggestedEntryPoint ? (
          <code className="rb-entry-path">
            {blueprint.suggestedEntryPoint}
          </code>
        ) : (
          <p className="rb-muted">
            No predefined entry point.
          </p>
        )}
      </section>
    </div>
  )
}

// ============================================================
// 5. Main architecture selector
// ============================================================

export function ResearchBlueprintSelector({
  catalog,
  disabled = false,
}: Props) {
  const {
    state,
    selectedBlueprint,
  } = catalog

  return (
    <section
      className="rb-selector"
      aria-label="Research architecture selector"
      aria-busy={state.status === 'loading'}
    >
      <div className="rb-selector-heading">
        <div>
          <h3>
            Research architecture
          </h3>

          <p className="rb-muted">
            Choose how your quantitative
            research workspace will be organized.
          </p>
        </div>

        <button
          type="button"
          className="rp-secondary rb-refresh"
          disabled={
            disabled
            || state.status === 'loading'
          }
          onClick={catalog.refresh}
          title="Refresh available architectures"
          aria-label="Refresh research architectures"
        >
          <RefreshCw size={15} />

          Refresh
        </button>
      </div>

      {/* Loading */}

      {(
        state.status === 'idle'
        || state.status === 'loading'
      ) && (
        <div
          className="rb-status"
          role="status"
        >
          Loading available research architectures...
        </div>
      )}

      {/* Request errors */}

      {state.status === 'error' && (
        <div
          className="rb-error-container"
          role="alert"
        >
          <div className="rp-error">
            {state.message}
          </div>

          <p>
            Research architectures could not
            be loaded from the server.
          </p>

          <button
            type="button"
            className="rp-secondary"
            disabled={disabled}
            onClick={catalog.refresh}
          >
            <RefreshCw size={15} />

            Retry
          </button>
        </div>
      )}

      {/* Successful catalog response */}

      {state.status === 'ready' && (
        <>
          {state.items.length === 0 ? (
            <div
              className="rb-status"
              role="status"
            >
              No research architectures are
              currently available.
            </div>
          ) : (
            <div className="rb-layout">
              {/* Architecture navigation */}

              <div
                className="rb-options"
                role="group"
                aria-label="Available research architectures"
              >
                {state.items.map((blueprint) => {
                  const selected =
                    selectedBlueprint?.identifier
                      === blueprint.identifier
                    && selectedBlueprint.version
                      === blueprint.version

                  return (
                    <button
                      key={
                        `${blueprint.identifier}:${blueprint.version}`
                      }
                      type="button"
                      className={
                        selected
                          ? 'rb-option rb-option-selected'
                          : 'rb-option'
                      }
                      aria-pressed={selected}
                      disabled={disabled}
                      onClick={() => {
                        catalog.select(
                          getResearchBlueprintIdentity(
                            blueprint,
                          ),
                        )
                      }}
                    >
                      {selected ? (
                        <CheckCircle2
                          size={19}
                          className="rb-selection-icon"
                        />
                      ) : (
                        <Circle
                          size={19}
                          className="rb-selection-icon"
                        />
                      )}

                      <span className="rb-option-content">
                        <strong>
                          {blueprint.displayName}
                        </strong>

                        <span className="rb-option-meta">
                          {complexityLabel(
                            blueprint.complexity,
                          )}

                          {' · '}

                          v{blueprint.version}
                        </span>
                      </span>
                    </button>
                  )
                })}
              </div>

              {/* Selected architecture preview */}

              <div className="rb-preview">
                {selectedBlueprint ? (
                  <BlueprintDetails
                    blueprint={selectedBlueprint}
                  />
                ) : (
                  <div className="rb-placeholder">
                    <FolderTree size={32} />

                    <strong>
                      Select a research architecture
                    </strong>

                    <p>
                      Choose an architecture to
                      preview its methodology,
                      recommended applications
                      and initial source structure.
                    </p>
                  </div>
                )}
              </div>
            </div>
          )}
        </>
      )}

      <p className="rb-persistence-note">
        Architecture definitions are provided
        by the QuantDesk server. The backend
        generates the initial workspace and
        records its blueprint version.
      </p>
    </section>
  )
}
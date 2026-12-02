import {
  useMemo,
  useState,
} from 'react'

import {
  ArrowLeft,
  CheckCircle2,
  GitMerge,
  RotateCcw,
} from 'lucide-react'

import type {
  PreparedDraftReconciliation,
} from '../../hooks/useResearchDraftRecovery'

import type {
  WorkspaceMergeChoice,
} from '../../types/workspaceMerge'

import {
  getNodePath,
} from '../../types/workspace'

import type {
  WorkspaceNode,
} from '../../types/workspace'

import './project-manager.css'

type Props = {
  session: PreparedDraftReconciliation
  onCancel: () => void
}

type NodePreviewProps = {
  label: string
  nodeId: string
  nodes: WorkspaceNode[]
}

// ============================================================
// 1. Read-only source preview
// ============================================================

function NodePreview({
  label,
  nodeId,
  nodes,
}: NodePreviewProps) {
  const node = nodes.find(
    (item) => item.id === nodeId,
  )

  return (
    <div
      style={{
        minWidth: 0,
        border: '1px solid currentColor',
        borderRadius: '6px',
        padding: '12px',
      }}
    >
      <strong>{label}</strong>

      {!node ? (
        <p>
          This item does not exist in this version.
          Selecting this side means deleting the item.
        </p>
      ) : (
        <>
          <p
            style={{
              overflowWrap: 'anywhere',
            }}
          >
            {getNodePath(nodes, node.id)}
          </p>

          {node.kind === 'folder' ? (
            <p>Folder</p>
          ) : (
            <textarea
              readOnly
              spellCheck={false}
              aria-label={`${label}: ${node.name}`}
              value={node.content}
              style={{
                display: 'block',
                boxSizing: 'border-box',
                width: '100%',
                height: '220px',
                resize: 'vertical',
                fontFamily: 'Consolas, monospace',
                fontSize: '13px',
                lineHeight: 1.5,
                background: 'transparent',
                color: 'inherit',
                border: '1px solid currentColor',
                borderRadius: '4px',
                padding: '10px',
              }}
            />
          )}
        </>
      )}
    </div>
  )
}

// ============================================================
// 2. Reconciliation interface
// ============================================================

export function ResearchReconciliationPanel({
  session,
  onCancel,
}: Props) {
  const snapshots = useMemo(
    () => session.plan.getSnapshots(),
    [session],
  )

  const initial = useMemo(
    () => session.plan.resolve(),
    [session],
  )

  const [choices, setChoices] = useState<
    Map<string, WorkspaceMergeChoice>
  >(
    () => new Map(),
  )

  const [error, setError] =
    useState<string | null>(null)

  const result = useMemo(
    () => session.plan.resolve(choices),
    [session, choices],
  )

  const serverNumber =
    snapshots.server.revision?.revisionNumber ?? 0

  const initialDirectIds =
    initial.status === 'conflict'
      ? initial.nodeConflicts.map(
          (conflict) => conflict.nodeId,
        )
      : []

  const structuralConflicts =
    result.status === 'conflict'
      ? result.structuralConflicts
      : []

  const structuralIds =
    structuralConflicts.flatMap(
      (conflict) => conflict.nodeIds,
    )

  const knownIds = new Set([
    ...snapshots.baseNodes.map(
      (node) => node.id,
    ),

    ...snapshots.localNodes.map(
      (node) => node.id,
    ),

    ...snapshots.server.nodes.map(
      (node) => node.id,
    ),
  ])

  // Keep previously resolved rows visible so users
  // can change their decisions before applying.
  const reviewIds = [
    ...new Set([
      ...initialDirectIds,
      ...structuralIds,
      ...choices.keys(),
    ]),
  ]
    .filter((id) => knownIds.has(id))
    .sort()

  function setChoice(
    nodeId: string,
    choice: WorkspaceMergeChoice | null,
  ): void {
    setError(null)

    setChoices((previous) => {
      const next = new Map(previous)

      if (choice === null) {
        next.delete(nodeId)
      } else {
        next.set(nodeId, choice)
      }

      return next
    })
  }

  function apply(): void {
    if (result.status !== 'ready') {
      return
    }

    setError(null)

    try {
      const applied = session.apply(choices)

      if (!applied) {
        setError(
          'The workspace changed before the merge could be applied. '
          + 'Cancel and prepare reconciliation again. '
          + 'Your original recovery draft remains available.',
        )
      }
    } catch (exception) {
      setError(
        exception instanceof Error
          ? exception.message
          : 'The reconciliation could not be applied.',
      )
    }
  }

  return (
    <div className="research-studio">
      <header className="rs-titlebar">
        <button
          type="button"
          className="rs-back-button"
          onClick={onCancel}
        >
          <ArrowLeft size={16} />
          Recovery
        </button>

        <span className="rs-title-divider" />

        <span className="rs-title">
          Resolve workspace conflicts
        </span>
      </header>

      <main className="rp-main">
        <div className="rp-content">
          <div className="rp-heading">
            <div>
              <h1>
                <GitMerge size={24} />
                {' '}
                Workspace reconciliation
              </h1>

              <p>
                {snapshots.server.project.name}
              </p>
            </div>
          </div>

          <p>
            Original revision:
            {' '}
            <strong>
              #{snapshots.baseRevisionNumber}
            </strong>

            {' · '}

            Current server revision:
            {' '}
            <strong>
              #{serverNumber}
            </strong>
          </p>

          <p>
            Independent changes are combined
            automatically. Conflicting changes
            require an explicit decision.
          </p>

          <p>
            Selecting a side replaces the entire
            file or folder node, including its
            name, location and content.
          </p>

          {error && (
            <div
              className="rp-error"
              role="alert"
            >
              {error}
            </div>
          )}

          {result.status === 'conflict' ? (
            <div
              className="rp-error"
              role="status"
            >
              <strong>
                {result.nodeConflicts.length}
                {' '}
                unresolved node conflicts
              </strong>

              <p>
                {result.structuralConflicts.length}
                {' '}
                structural conflicts
              </p>

              {result.structuralConflicts.map(
                (conflict) => (
                  <p
                    key={JSON.stringify([
                      conflict.kind,
                      conflict.nodeIds,
                    ])}
                  >
                    {conflict.message}
                  </p>
                ),
              )}
            </div>
          ) : (
            <div
              role="status"
              style={{
                margin: '16px 0',
              }}
            >
              <CheckCircle2 size={18} />
              {' '}
              <strong>
                Reconciliation is ready.
              </strong>

              <p>
                {result.nodes.length}
                {' '}
                workspace items in the
                merged result.
              </p>

              <p>
                {result.dirty
                  ? 'The merged source will remain unsaved until you save it to the server.'
                  : 'The merged source matches the current saved server workspace.'}
              </p>
            </div>
          )}

          {/* Explicit conflict decisions */}

          {reviewIds.map((id) => {
            const original =
              snapshots.baseNodes.find(
                (node) => node.id === id,
              )

            const local =
              snapshots.localNodes.find(
                (node) => node.id === id,
              )

            const server =
              snapshots.server.nodes.find(
                (node) => node.id === id,
              )

            const name =
              local?.name
              ?? server?.name
              ?? original?.name
              ?? id

            const choice = choices.get(id)

            const unresolved =
              result.status === 'conflict'
              && result.nodeConflicts.some(
                (conflict) =>
                  conflict.nodeId === id,
              )

            const structural =
              structuralIds.includes(id)

            return (
              <section
                key={id}
                style={{
                  border: '1px solid currentColor',
                  borderRadius: '8px',
                  padding: '16px',
                  margin: '16px 0',
                }}
              >
                <h2
                  style={{
                    fontSize: '16px',
                    marginTop: 0,
                  }}
                >
                  {name}
                </h2>

                <p>
                  {unresolved
                    ? 'Unresolved node conflict'
                    : structural
                      ? 'Structural conflict'
                      : choice
                        ? `Selected: ${choice}`
                        : 'Automatic decision'}
                </p>

                <small>
                  Node ID: {id}
                </small>

                <div
                  style={{
                    display: 'grid',
                    gridTemplateColumns:
                      'repeat(auto-fit, minmax(240px, 1fr))',
                    gap: '12px',
                    marginTop: '12px',
                  }}
                >
                  <NodePreview
                    label="Local draft"
                    nodeId={id}
                    nodes={snapshots.localNodes}
                  />

                  <NodePreview
                    label="Current server"
                    nodeId={id}
                    nodes={snapshots.server.nodes}
                  />
                </div>

                <details
                  style={{
                    marginTop: '12px',
                  }}
                >
                  <summary>
                    View original base version
                  </summary>

                  <NodePreview
                    label="Original base"
                    nodeId={id}
                    nodes={snapshots.baseNodes}
                  />
                </details>

                <fieldset
                  style={{
                    border: 0,
                    padding: 0,
                    marginTop: '16px',
                    display: 'flex',
                    flexWrap: 'wrap',
                    gap: '16px',
                  }}
                >
                  <legend>
                    Choose a resolution
                  </legend>

                  <label>
                    <input
                      type="radio"
                      name={`merge-choice-${id}`}
                      checked={choice === 'local'}
                      onChange={() =>
                        setChoice(id, 'local')
                      }
                    />

                    {' '}

                    {local
                      ? 'Keep local item'
                      : 'Delete — local version'}
                  </label>

                  <label>
                    <input
                      type="radio"
                      name={`merge-choice-${id}`}
                      checked={choice === 'server'}
                      onChange={() =>
                        setChoice(id, 'server')
                      }
                    />

                    {' '}

                    {server
                      ? 'Keep server item'
                      : 'Delete — server version'}
                  </label>

                  <button
                    type="button"
                    className="rp-secondary"
                    disabled={choice === undefined}
                    onClick={() =>
                      setChoice(id, null)
                    }
                  >
                    Reset decision
                  </button>
                </fieldset>
              </section>
            )
          })}

          {/* Final result preview */}

          {result.status === 'ready' && (
            <details>
              <summary>
                View merged workspace
              </summary>

              <ul>
                {result.nodes.map((node) => (
                  <li key={node.id}>
                    {getNodePath(
                      result.nodes,
                      node.id,
                    )}

                    {' '}
                    ({node.kind})
                  </li>
                ))}
              </ul>
            </details>
          )}

          <div
            className="rp-form-actions"
            style={{
              marginTop: '24px',
              flexWrap: 'wrap',
            }}
          >
            <button
              type="button"
              className="rp-secondary"
              onClick={onCancel}
            >
              Cancel
            </button>

            <button
              type="button"
              className="rp-secondary"
              disabled={choices.size === 0}
              onClick={() => {
                setChoices(new Map())
                setError(null)
              }}
            >
              <RotateCcw size={15} />
              Reset all decisions
            </button>

            <button
              type="button"
              className="rp-primary"
              disabled={result.status !== 'ready'}
              onClick={apply}
            >
              Apply reconciliation
            </button>
          </div>

          <p>
            Applying the reconciliation does not
            create a PostgreSQL revision.
            The original browser recovery draft
            is retained.
          </p>
        </div>
      </main>
    </div>
  )
}
import {
  useContext,
  useId,
  useMemo,
  useState,
} from 'react'

import { DiffEditor } from '@monaco-editor/react'

import {
  ArrowLeft,
  CheckCircle2,
  GitMerge,
  RotateCcw,
} from 'lucide-react'

import {
  ResearchThemeContext,
} from '../settings/ResearchThemeContext'

import {
  resolveMonacoTheme,
} from '../../types/preferences'

import type {
  ReconciliationPlan,
} from '../../types/workspaceReconciliation'

import type {
  WorkspaceMergeChoice,
} from '../../types/workspaceMerge'

import {
  getNodePath,
  resolveEditorLanguage,
} from '../../types/workspace'

import type {
  WorkspaceNode,
} from '../../types/workspace'

import './project-manager.css'

// ============================================================
// 1. Component contracts
// ============================================================

type Props = {
  session: {
    plan: ReconciliationPlan

    apply: (
      choices: ReadonlyMap<string, WorkspaceMergeChoice>,
    ) => boolean
  }

  onCancel: () => void

  backLabel?: string
}

type NodePreviewProps = {
  label: string
  nodeId: string
  nodes: WorkspaceNode[]
}

type SourceDiffPreviewProps = {
  local: WorkspaceNode
  server: WorkspaceNode
}

// ============================================================
// 2. Read-only source preview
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
// 3. Read-only Monaco diff preview
// ============================================================

function SourceDiffPreview({
  local,
  server,
}: SourceDiffPreviewProps) {
  const [expanded, setExpanded] =
    useState(false)

  const preferences =
    useContext(ResearchThemeContext)

  const instanceId = useId()

  const modelRoot =
    `inmemory://quantdesk-reconciliation/${encodeURIComponent(instanceId)}`

  if (
    local.kind !== 'file'
    || server.kind !== 'file'
  ) {
    return null
  }

  const theme = resolveMonacoTheme(
    preferences.theme,
    'quantdesk-research',
  )

  return (
    <div
      style={{
        marginTop: '16px',
      }}
    >
      <button
        type="button"
        className="rp-secondary"
        aria-expanded={expanded}
        onClick={() => {
          setExpanded(
            (previous) => !previous,
          )
        }}
      >
        {expanded
          ? 'Hide Monaco comparison'
          : 'Compare changes in Monaco'}
      </button>

      {expanded && (
        <>
          <div
            style={{
              display: 'grid',
              gridTemplateColumns: '1fr 1fr',
              gap: '12px',
              margin: '12px 0',
            }}
          >
            <strong>
              Current server
            </strong>

            <strong>
              Local working copy
            </strong>
          </div>

          <div
            style={{
              height: '360px',
              overflow: 'hidden',
              border: '1px solid var(--rs-border)',
              borderRadius: '6px',
            }}
          >
            <DiffEditor
              width="100%"
              height="100%"

              original={server.content}
              modified={local.content}

              originalLanguage={
                resolveEditorLanguage(
                  server.name,
                )
              }

              modifiedLanguage={
                resolveEditorLanguage(
                  local.name,
                )
              }

              originalModelPath={
                `${modelRoot}/server/${encodeURIComponent(server.name)}`
              }

              modifiedModelPath={
                `${modelRoot}/local/${encodeURIComponent(local.name)}`
              }

              keepCurrentOriginalModel={false}

              keepCurrentModifiedModel={false}

              theme={theme}

              // Register the same Graphite theme used
              // by PythonEditor. Recovery can be opened
              // before the main editor has been mounted.

              beforeMount={(monaco) => {
                monaco.editor.defineTheme(
                  'quantdesk-research',
                  {
                    base: 'vs-dark',

                    inherit: true,

                    rules: [],

                    colors: {
                      'editor.background':
                        '#191b1e',

                      'editor.foreground':
                        '#d4d7dd',

                      'editorLineNumber.foreground':
                        '#626872',

                      'editorLineNumber.activeForeground':
                        '#c8cdd5',

                      'editorCursor.foreground':
                        '#a6c4e8',

                      'editor.lineHighlightBackground':
                        '#ffffff07',

                      'editor.selectionBackground':
                        '#365778',

                      'editorIndentGuide.background1':
                        '#30343a',

                      'editorIndentGuide.activeBackground1':
                        '#505862',

                      'editorWidget.background':
                        '#24272b',

                      'editorWidget.border':
                        '#3b4149',
                    },
                  },
                )
              }}

              options={{
                readOnly: true,

                originalEditable: false,

                renderSideBySide: true,

                enableSplitViewResizing: true,

                automaticLayout: true,

                minimap: {
                  enabled: false,
                },

                scrollBeyondLastLine: false,

                fontSize:
                  preferences.editor.fontSize,

                fontFamily:
                  "'Cascadia Code', Consolas, monospace",
              }}
            />
          </div>

          <small>
            Read-only comparison. Resolve the
            conflict using the choices below.
          </small>
        </>
      )}
    </div>
  )
}

// ============================================================
// 4. Reconciliation interface
// ============================================================

export function ResearchReconciliationPanel({
  session,
  onCancel,
  backLabel = 'Recovery',
}: Props) {
  const preferences =
    useContext(ResearchThemeContext)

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

  const localLabel =
    snapshots.source.kind === 'live-conflict'
      ? 'Local working copy'
      : 'Local draft'

  // ==========================================================
  // 5. Direct and structural conflict discovery
  // ==========================================================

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

  // ==========================================================
  // 6. Explicit conflict decisions
  // ==========================================================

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

  // ==========================================================
  // 7. Guarded reconciliation application
  // ==========================================================

  function apply(): void {
    if (result.status !== 'ready') {
      return
    }

    setError(null)

    try {
      const applied =
        session.apply(choices)

      if (!applied) {
        setError(
          'The workspace changed before the merge could be applied. '
          + 'Cancel and prepare reconciliation again. '
          + 'Your original recovery backup remains available.',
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

  // ==========================================================
  // 8. Main reconciliation interface
  // ==========================================================

  return (
    <div
      className="research-studio"
      data-research-theme={preferences.theme}
    >
      {/* Titlebar */}

      <header className="rs-titlebar">
        <button
          type="button"
          className="rs-back-button"
          onClick={onCancel}
        >
          <ArrowLeft size={16} />
          {backLabel}
        </button>

        <span className="rs-title-divider" />

        <span className="rs-title">
          Resolve workspace conflicts
        </span>
      </header>

      <main className="rp-main">
        <div className="rp-content">
          {/* Heading */}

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

          {/* Revision information */}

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

          {/* Application errors */}

          {error && (
            <div
              className="rp-error"
              role="alert"
            >
              {error}
            </div>
          )}

          {/* Reconciliation status */}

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

          {/* ==================================================
              9. Individual conflict cards
              ================================================== */}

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

            const choice =
              choices.get(id)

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
                {/* Conflict identity */}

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

                {/* Side-by-side source previews */}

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
                    label={localLabel}
                    nodeId={id}
                    nodes={snapshots.localNodes}
                  />

                  <NodePreview
                    label="Current server"
                    nodeId={id}
                    nodes={snapshots.server.nodes}
                  />
                </div>

                {/* Independent Monaco diff preview */}

                {local?.kind === 'file'
                  && server?.kind === 'file' && (
                    <SourceDiffPreview
                      local={local}
                      server={server}
                    />
                  )}

                {/* Original common ancestor */}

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

                {/* Explicit resolution choices */}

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
                      onChange={() => {
                        setChoice(
                          id,
                          'local',
                        )
                      }}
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
                      onChange={() => {
                        setChoice(
                          id,
                          'server',
                        )
                      }}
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
                    onClick={() => {
                      setChoice(id, null)
                    }}
                  >
                    Reset decision
                  </button>
                </fieldset>
              </section>
            )
          })}

          {/* ==================================================
              10. Final merged workspace preview
              ================================================== */}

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

          {/* ==================================================
              11. Reconciliation actions
              ================================================== */}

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

          {/* Persistence notice */}

          <p>
            Applying the reconciliation does not
            create a PostgreSQL revision.
            The original browser recovery backup
            is retained.
          </p>
        </div>
      </main>
    </div>
  )
}
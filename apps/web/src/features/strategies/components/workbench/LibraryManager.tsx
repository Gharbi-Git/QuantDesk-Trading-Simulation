import { useMemo } from 'react'

import {
  CircleDashed,
  FileText,
  Package,
  PackageOpen,
} from 'lucide-react'

import {
  inspectDependencyManifest,
  unavailableEnvironment,
} from '../../types/libraryManager'

import type {
  WorkspaceNode,
} from '../../types/workspace'

import './library-manager.css'

type Props = {
  nodes: WorkspaceNode[]
  onOpenFile: (id: string) => void
}

const PREVIEW_LIMIT = 200

export function LibraryManager({
  nodes,
  onOpenFile,
}: Props) {
  const manifest = useMemo(
    () => inspectDependencyManifest(nodes),
    [nodes],
  )

  return (
    <div
      className="rs-library-manager"
      aria-label="Library Manager"
    >
      <div className="rs-panel-heading">
        Library Manager
      </div>

      {/* Python runtime */}

      <section
        className="rs-library-section"
        aria-labelledby="rs-library-runtime"
      >
        <h3 id="rs-library-runtime">
          Python environment
        </h3>

        <div className="rs-library-runtime">
          <Package
            size={18}
            aria-hidden="true"
          />

          <div>
            <strong>
              Python runtime
            </strong>

            <p>
              Not provisioned by Research Studio
            </p>
          </div>
        </div>

        <p className="rs-library-state">
          <CircleDashed
            size={14}
            aria-hidden="true"
          />

          {unavailableEnvironment.label}
        </p>

        <p>
          {unavailableEnvironment.detail}
        </p>
      </section>

      {/* Approved package catalog */}

      <section
        className="rs-library-section"
        aria-labelledby="rs-library-catalog"
      >
        <h3 id="rs-library-catalog">
          Approved libraries
        </h3>

        <div className="rs-library-empty">
          <PackageOpen
            size={24}
            aria-hidden="true"
          />

          <strong>
            Library catalog unavailable
          </strong>

          <p>
            Approved packages will appear when
            the environment service is connected.
          </p>
        </div>
      </section>

      {/* Project dependency manifest */}

      <section
        className="rs-library-section"
        aria-labelledby="rs-library-manifest"
      >
        <h3 id="rs-library-manifest">
          Dependency manifest
        </h3>

        {manifest.kind === 'missing' ? (
          <p>
            No root requirements.txt.
            You can create one in Explorer.
          </p>
        ) : manifest.kind === 'not-file' ? (
          <p>
            requirements.txt must be a file,
            not a folder.
          </p>
        ) : (
          <>
            <button
              type="button"
              className="rs-library-open-file"
              title="Open requirements.txt in the editor"
              onClick={() =>
                onOpenFile(manifest.fileId)
              }
            >
              <FileText
                size={15}
                aria-hidden="true"
              />

              <span>
                requirements.txt
              </span>
            </button>

            <p>
              Requested declarations from the
              current workspace, including
              unsaved edits. Approval and
              installation are not verified.
            </p>

            {manifest.declarations.length === 0 ? (
              <p>
                No dependency declarations.
              </p>
            ) : (
              <>
                <p>
                  {manifest.declarations.length}
                  {' '}declaration lines
                </p>

                <ul
                  className="rs-library-declarations"
                  aria-label="Requested dependency declarations"
                >
                  {manifest.declarations
                    .slice(0, PREVIEW_LIMIT)
                    .map(({ line, text }) => (
                      <li key={line}>
                        <span className="rs-library-line">
                          {line}
                        </span>

                        <code>
                          {text}
                        </code>
                      </li>
                    ))}
                </ul>

                {manifest.declarations.length >
                  PREVIEW_LIMIT && (
                  <p>
                    Showing the first
                    {' '}{PREVIEW_LIMIT}
                    {' '}lines. Open the manifest
                    to inspect the rest.
                  </p>
                )}
              </>
            )}
          </>
        )}
      </section>
    </div>
  )
}

import { useRef, useState } from 'react'

import {
  ChevronDown,
  Play,
  Square,
} from 'lucide-react'

import type {
  ExecutionAction,
} from '../../types/executionActions'

import { unavailableEnvironment } from '../../types/libraryManager'
import './execution-controls.css'

type RunMode =
  | 'run-file'
  | 'run-project'

type Props = {
  activePythonFileId: string | null
  onAction: (action: ExecutionAction) => void
}

export function ExecutionControls({
  activePythonFileId,
  onAction,
}: Props) {
  const [mode, setMode] =
    useState<RunMode>('run-file')

  const menu =
    useRef<HTMLDetailsElement>(null)

  const summary =
    useRef<HTMLElement>(null)

  const label =
    mode === 'run-file'
      ? 'Run File'
      : 'Run Project'

  const disabled =
    mode === 'run-file' &&
    !activePythonFileId

  function selectMode(next: RunMode) {
    setMode(next)

    if (menu.current) {
      menu.current.open = false
    }

    summary.current?.focus()
  }

  return (
    <div className="rs-execution-controls">

      <div className="rs-run-split">

        <button
          type="button"
          className="rs-tool-button rs-run-button"
          disabled={disabled}
          title={
            disabled
              ? 'Select a Python file'
              : 'Runtime not connected ? show request target'
          }
          onClick={() =>
            onAction(
              mode === 'run-file'
                ? {
                    kind: 'run-file',
                    fileId: activePythonFileId,
                  }
                : { kind: 'run-project' },
            )
          }
        >
          <Play size={15} />

          {label}
        </button>

        <details
          ref={menu}
          className="rs-run-menu"
          onBlur={(event) => {
            if (
              !event.currentTarget.contains(
                event.relatedTarget as Node | null,
              )
            ) {
              event.currentTarget.open = false
            }
          }}
          onKeyDown={(event) => {
            if (event.key === 'Escape') {
              event.preventDefault()
              event.stopPropagation()

              event.currentTarget.open = false

              summary.current?.focus()
            }
          }}
        >
          <summary
            ref={summary}
            title="Choose run mode"
            aria-label="Choose run mode"
          >
            <ChevronDown size={15} />
          </summary>

          <div className="rs-run-menu-items">

            <button
              type="button"
              aria-pressed={mode === 'run-file'}
              onClick={() => selectMode('run-file')}
            >
              Run File
            </button>

            <button
              type="button"
              aria-pressed={mode === 'run-project'}
              onClick={() => selectMode('run-project')}
            >
              Run Project
            </button>

          </div>
        </details>

      </div>

      <button
        type="button"
        className="rs-icon-button"
        title="Stop ? no active execution"
        aria-label="Stop execution"
        disabled
      >
        <Square size={14} />
      </button>

      <span className="rs-execution-unavailable">
        {unavailableEnvironment.label}
      </span>

    </div>
  )
}

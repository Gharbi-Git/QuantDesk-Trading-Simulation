
import {
  useEffect,
  useRef,
  useState,
} from 'react'

import { X } from 'lucide-react'

import {
  parseEditorPosition,
} from '../../types/editorTabs'

import type {
  EditorPosition,
} from '../../types/editorTabs'

type Props = {
  filename: string
  lineCount: number
  currentLine: number
  onNavigate: (
    position: EditorPosition,
  ) => void
  onDismiss: () => void
}

export function GoToLineDialog({
  filename,
  lineCount,
  currentLine,
  onNavigate,
  onDismiss,
}: Props) {
  const dialogRef =
    useRef<HTMLDialogElement>(null)

  const inputRef =
    useRef<HTMLInputElement>(null)

  const [value, setValue] =
    useState(String(currentLine))

  const [error, setError] =
    useState('')

  useEffect(() => {
    const dialog =
      dialogRef.current

    if (!dialog) return

    if (!dialog.open) {
      dialog.showModal()
    }

    inputRef.current?.focus()
    inputRef.current?.select()

    return () => {
      if (dialog.open) {
        dialog.close()
      }
    }
  }, [])

  return (
    <dialog
      ref={dialogRef}
      className="rs-goto-dialog"
      aria-label="Go to line"
      onCancel={(event) => {
        event.preventDefault()
        onDismiss()
      }}
      onClick={(event) => {
        if (
          event.target ===
          event.currentTarget
        ) {
          onDismiss()
        }
      }}
    >
      <form
        className="rs-goto-content"
        onSubmit={(event) => {
          event.preventDefault()

          try {
            const position =
              parseEditorPosition(
                value,
                lineCount,
              )

            onNavigate(position)
          } catch (exception) {
            setError(
              exception instanceof Error
                ? exception.message
                : 'Invalid editor position.',
            )
          }
        }}
      >
        <div className="rs-goto-heading">
          <strong>Go to Line</strong>

          <button
            type="button"
            onClick={onDismiss}
            aria-label="Close Go to Line"
          >
            <X size={16} />
          </button>
        </div>

        <span
          className="rs-goto-filename"
          translate="no"
        >
          {filename}
        </span>

        <input
          ref={inputRef}
          type="text"
          value={value}
          aria-label="Line and column"
          aria-invalid={Boolean(error)}
          placeholder="42 or 42:8"
          autoComplete="off"
          spellCheck={false}
          autoCorrect="off"
          autoCapitalize="none"
          data-gramm="false"
          data-gramm_editor="false"
          data-enable-grammarly="false"
          onChange={(event) => {
            setValue(
              event.currentTarget.value,
            )

            setError('')
          }}
        />

        <div className="rs-goto-help">
          Enter a line number from 1 to{' '}
          {lineCount}, or use line:column.
        </div>

        {error && (
          <div
            className="rs-tab-create-error"
            role="alert"
          >
            {error}
          </div>
        )}

        <div className="rs-goto-actions">
          <button
            type="button"
            onClick={onDismiss}
          >
            Cancel
          </button>

          <button
            type="submit"
            className="rs-goto-primary"
          >
            Go to Line
          </button>
        </div>
      </form>
    </dialog>
  )
}

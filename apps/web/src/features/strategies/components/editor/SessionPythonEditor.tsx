
import type { OnMount } from '@monaco-editor/react'

import { PythonEditor } from './PythonEditor'

import {
  loadEditorView,
  saveEditorView,
} from '../../types/session'

import type {
  EditorView,
} from '../../types/session'

type Props = {
  ownerId: string
  projectId: string
  fileId: string
  filename: string
  value: string
  onChange: (value: string) => void
}

export function SessionPythonEditor({
  ownerId,
  projectId,
  fileId,
  filename,
  value,
  onChange,
}: Props) {
  const handleMount: OnMount = (
    editor,
    monaco,
  ) => {
    let latest: EditorView | null = null

    let timer: number | undefined

    let initialized = false

    function flush() {
      if (timer !== undefined) {
        window.clearTimeout(timer)
        timer = undefined
      }

      if (!latest) return

      try {
        saveEditorView(
          localStorage,
          ownerId,
          projectId,
          fileId,
          latest,
        )
      } catch {
        // Editor persistence must not prevent editing.
      }
    }

    function capture() {
      if (!initialized) return

      const position = editor.getPosition()

      if (!position) return

      latest = {
        lineNumber: position.lineNumber,
        column: position.column,
        scrollTop: editor.getScrollTop(),
        scrollLeft: editor.getScrollLeft(),
      }

      if (timer !== undefined) return

      timer = window.setTimeout(
        flush,
        250,
      )
    }

    function restore() {
      try {
        const view = loadEditorView(
          localStorage,
          ownerId,
          projectId,
          fileId,
        )

        const model = editor.getModel()

        if (view && model) {
          const position = model.validatePosition({
            lineNumber: view.lineNumber,
            column: view.column,
          })

          editor.setPosition(position)

          editor.setScrollPosition(
            {
              scrollTop: view.scrollTop,
              scrollLeft: view.scrollLeft,
            },
            monaco.editor.ScrollType.Immediate,
          )

          latest = {
            lineNumber: position.lineNumber,
            column: position.column,
            scrollTop: editor.getScrollTop(),
            scrollLeft: editor.getScrollLeft(),
          }
        }
      } catch {
        // Use the default editor position if unavailable.
      }

      initialized = true
    }

    // Allow the editor to complete its initial layout.

    const frame = window.requestAnimationFrame(
      restore,
    )

    const cursorSubscription =
      editor.onDidChangeCursorPosition(capture)

    const scrollSubscription =
      editor.onDidScrollChange(capture)

    window.addEventListener(
      'pagehide',
      flush,
    )

    editor.onDidDispose(() => {
      window.cancelAnimationFrame(frame)

      flush()

      cursorSubscription.dispose()
      scrollSubscription.dispose()

      window.removeEventListener(
        'pagehide',
        flush,
      )
    })
  }

  return (
    <PythonEditor
      fileId={`${ownerId}/${projectId}/${fileId}`}
      filename={filename}
      value={value}
      onChange={onChange}
      onMount={handleMount}
    />
  )
}

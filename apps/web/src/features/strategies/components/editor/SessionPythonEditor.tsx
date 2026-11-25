
import { useEffect, useState } from 'react'

import type {
  OnMount,
} from '@monaco-editor/react'

import { PythonEditor } from './PythonEditor'

import {
  loadEditorView,
  saveEditorView,
} from '../../types/session'

import type {
  EditorView,
} from '../../types/session'

import type {
  EditorCursor,
  EditorNavigation,
} from '../../types/editorTabs'

type StandaloneEditor =
  Parameters<OnMount>[0]

type Props = {
  ownerId: string
  projectId: string
  fileId: string
  filename: string
  value: string
  onChange: (value: string) => void
  navigation: EditorNavigation | null
  onNavigationHandled: (
    navigation: EditorNavigation,
  ) => void
  onCursorChange: (
    cursor: EditorCursor,
  ) => void
}

export function SessionPythonEditor({
  ownerId,
  projectId,
  fileId,
  filename,
  value,
  onChange,
  navigation,
  onNavigationHandled,
  onCursorChange,
}: Props) {
  const [readyEditor, setReadyEditor] =
    useState<StandaloneEditor | null>(null)

  const handleMount: OnMount = (
    editor,
    monaco,
  ) => {
    let latest: EditorView | null = null

    let lastPublishedCursor:
      EditorCursor | null = null

    let timer: number | undefined

    let initialized = false
    let disposed = false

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
        // Editor persistence is optional.
      }
    }

    function publishCursor(
      lineNumber: number,
      column: number,
    ) {
      if (
        lastPublishedCursor?.lineNumber ===
          lineNumber &&
        lastPublishedCursor?.column ===
          column
      ) {
        return
      }

      lastPublishedCursor = {
        fileId,
        lineNumber,
        column,
      }

      onCursorChange(
        lastPublishedCursor,
      )
    }

    function capture() {
      if (
        !initialized ||
        disposed
      ) {
        return
      }

      const position =
        editor.getPosition()

      if (!position) return

      latest = {
        lineNumber: position.lineNumber,
        column: position.column,
        scrollTop: editor.getScrollTop(),
        scrollLeft: editor.getScrollLeft(),
      }

      publishCursor(
        position.lineNumber,
        position.column,
      )

      if (timer !== undefined) {
        return
      }

      timer = window.setTimeout(
        flush,
        250,
      )
    }

    function restore() {
      if (disposed) return

      try {
        const view = loadEditorView(
          localStorage,
          ownerId,
          projectId,
          fileId,
        )

        const model = editor.getModel()

        if (view && model) {
          const position =
            model.validatePosition({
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
        }
      } catch {
        // Fall back to the default editor view.
      }

      initialized = true

      capture()

      setReadyEditor(editor)
    }

    // Restore the saved view before applying
    // any newly requested navigation.

    const frame =
      window.requestAnimationFrame(
        restore,
      )

    const cursorSubscription =
      editor.onDidChangeCursorPosition(
        capture,
      )

    const scrollSubscription =
      editor.onDidScrollChange(
        capture,
      )

    window.addEventListener(
      'pagehide',
      flush,
    )

    editor.onDidDispose(() => {
      disposed = true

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

  // Navigation runs only after Monaco has
  // mounted and restored its previous view.

  useEffect(() => {
    if (
      !readyEditor ||
      !navigation ||
      navigation.fileId !== fileId
    ) {
      return
    }

    const frame =
      window.requestAnimationFrame(() => {
        const model =
          readyEditor.getModel()

        if (!model) return

        const position =
          model.validatePosition({
            lineNumber:
              navigation.lineNumber,

            column:
              navigation.column,
          })

        readyEditor.setPosition(
          position,
        )

        readyEditor.revealPositionInCenter(
          position,
        )

        readyEditor.focus()

        onCursorChange({
          fileId,
          lineNumber:
            position.lineNumber,
          column:
            position.column,
        })

        onNavigationHandled(
          navigation,
        )
      })

    return () => {
      window.cancelAnimationFrame(frame)
    }
  }, [
    readyEditor,
    navigation,
    fileId,
    onCursorChange,
    onNavigationHandled,
  ])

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

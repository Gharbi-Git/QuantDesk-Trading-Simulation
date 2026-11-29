
import {
  useEffect,
  useState,
} from 'react'

import type {
  OnMount,
} from '@monaco-editor/react'

import {
  PythonEditor,
} from './PythonEditor'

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

import type {
  GroupId,
} from '../../types/editorGroups'

type StandaloneEditor =
  Parameters<OnMount>[0]

type TextModel = NonNullable<
  ReturnType<StandaloneEditor['getModel']>
>

// Multiple editor groups may reference
// the same Monaco document.

const modelReferences =
  new WeakMap<TextModel, number>()

function retainModel(model: TextModel) {
  modelReferences.set(
    model,
    (modelReferences.get(model) ?? 0) + 1,
  )

  let released = false

  return () => {
    if (released) return

    released = true

    const remaining = Math.max(
      0,
      (modelReferences.get(model) ?? 1) - 1,
    )

    modelReferences.set(
      model,
      remaining,
    )

    // Wait until the editor has detached
    // from the shared document before disposal.

    window.setTimeout(() => {
      if (
        (modelReferences.get(model) ?? 0) === 0 &&
        !model.isDisposed() &&
        !model.isAttachedToEditor()
      ) {
        model.dispose()

        modelReferences.delete(model)
      }
    }, 0)
  }
}

type Props = {
  ownerId: string
  projectId: string
  groupId: GroupId
  fileId: string
  filename: string
  value: string

  onChange: (
    value: string,
  ) => void

  navigation: EditorNavigation | null

  onNavigationHandled: (
    navigation: EditorNavigation,
  ) => void

  onCursorChange: (
    cursor: EditorCursor,
  ) => void

  onFocus: () => void

  onRegisterFocus: (
    focus: (() => void) | null,
  ) => void
}

export function SessionPythonEditor({
  ownerId,
  projectId,
  groupId,
  fileId,
  filename,
  value,
  onChange,
  navigation,
  onNavigationHandled,
  onCursorChange,
  onFocus,
  onRegisterFocus,
}: Props) {
  const [readyEditor, setReadyEditor] =
    useState<StandaloneEditor | null>(null)

  // The primary group retains the existing
  // editor-view storage keys.
  //
  // Secondary editors have independent
  // cursor and scroll positions.

  const viewId =
    groupId === 'primary'
      ? fileId
      : `secondary:${fileId}`

  // Monaco editor initialization.

  const handleMount: OnMount = (
    editor,
    monaco,
  ) => {
    let latest: EditorView | null = null

    let lastCursor: EditorCursor | null = null

    let timer: number | undefined

    let initialized = false
    let disposed = false

    const model = editor.getModel()

    const releaseModel =
      model
        ? retainModel(model)
        : () => {}

    // Persist the current editor view.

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
          viewId,
          latest,
        )
      } catch {
        // Editor view persistence is optional.
      }
    }

    // Capture independent cursor and
    // scroll positions for this editor.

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

        scrollTop:
          editor.getScrollTop(),

        scrollLeft:
          editor.getScrollLeft(),
      }

      // Only publish when cursor coordinates
      // actually change.

      if (
        lastCursor?.lineNumber !==
          position.lineNumber ||
        lastCursor?.column !==
          position.column
      ) {
        lastCursor = {
          fileId,

          lineNumber:
            position.lineNumber,

          column:
            position.column,
        }

        onCursorChange(lastCursor)
      }

      // Avoid writing to localStorage
      // on every cursor or scroll event.

      if (timer === undefined) {
        timer = window.setTimeout(
          flush,
          250,
        )
      }
    }

    // Restore the previous editor view
    // before accepting navigation requests.

    const frame =
      window.requestAnimationFrame(() => {
        if (disposed) return

        try {
          const view = loadEditorView(
            localStorage,
            ownerId,
            projectId,
            viewId,
          )

          const currentModel =
            editor.getModel()

          if (view && currentModel) {
            const position =
              currentModel.validatePosition({
                lineNumber:
                  view.lineNumber,

                column:
                  view.column,
              })

            editor.setPosition(position)

            editor.setScrollPosition(
              {
                scrollTop:
                  view.scrollTop,

                scrollLeft:
                  view.scrollLeft,
              },
              monaco.editor.ScrollType.Immediate,
            )
          }
        } catch {
          // Fall back to the default view.
        }

        initialized = true

        capture()

        setReadyEditor(editor)
      })

    // Monaco subscriptions.

    const cursorSubscription =
      editor.onDidChangeCursorPosition(
        capture,
      )

    const scrollSubscription =
      editor.onDidScrollChange(
        capture,
      )

    const focusSubscription =
      editor.onDidFocusEditorWidget(
        onFocus,
      )

    window.addEventListener(
      'pagehide',
      flush,
    )

    // Clean up this editor view without
    // destroying a model still used by
    // another editor group.

    editor.onDidDispose(() => {
      disposed = true

      window.cancelAnimationFrame(frame)

      flush()

      cursorSubscription.dispose()
      scrollSubscription.dispose()
      focusSubscription.dispose()

      window.removeEventListener(
        'pagehide',
        flush,
      )

      releaseModel()
    })
  }

  // Register the editor focus function
  // with the parent workbench.
  //
  // This supports:
  // - Focus Other Editor Group
  // - Focusing newly created split editors
  // - Focusing the destination of moved tabs
  // - Focusing a surviving editor group

  useEffect(() => {
    if (!readyEditor) return

    onRegisterFocus(() => {
      if (readyEditor.getModel()) {
        readyEditor.focus()
      }
    })

    return () => {
      onRegisterFocus(null)
    }
  }, [
    readyEditor,
    onRegisterFocus,
  ])

  // Apply exact file, line and column
  // navigation after restoration.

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

        readyEditor.setPosition(position)

        readyEditor.revealPositionInCenter(
          position,
        )

        readyEditor.focus()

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
    onNavigationHandled,
  ])

  // Important:
  //
  // groupId is intentionally excluded
  // from the Monaco document identity.
  //
  // Two groups displaying the same file
  // must use the same document model.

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

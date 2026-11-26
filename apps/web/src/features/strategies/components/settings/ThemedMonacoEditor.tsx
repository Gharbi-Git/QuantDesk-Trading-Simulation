
import {
  useContext,
  useEffect,
  useMemo,
  useState,
} from 'react'

import type {
  ComponentProps,
} from 'react'

import Editor from '@monaco-editor/react'

import type {
  OnMount,
} from '@monaco-editor/react'

import {
  ResearchThemeContext,
} from './ResearchThemeContext'

import {
  resolveMonacoTheme,
} from '../../types/preferences'

import {
  buildEditorOptions,
  buildModelOptions,
} from '../../types/editorOptions'

type Props = ComponentProps<typeof Editor>

type StandaloneEditor =
  Parameters<OnMount>[0]

export function ThemedMonacoEditor(
  props: Props,
) {
  const preferences = useContext(
    ResearchThemeContext,
  )

  const [instance, setInstance] =
    useState<StandaloneEditor | null>(
      null,
    )

  const editorPreferences =
    preferences.editor

  const monacoTheme = resolveMonacoTheme(
    preferences.theme,
    props.theme ?? 'vs-dark',
  )

  const options = useMemo(
    () =>
      buildEditorOptions(
        editorPreferences,
        props.options,
      ),
    [
      editorPreferences,
      props.options,
    ],
  )

  const handleMount: OnMount = (
    editor,
    monaco,
  ) => {
    setInstance(editor)

    // Preserve the original session
    // initialization and lifecycle.

    props.onMount?.(
      editor,
      monaco,
    )
  }

  // Apply indentation preferences to the
  // currently attached shared document.

  useEffect(() => {
    if (!instance) return

    const modelOptions =
      buildModelOptions(
        editorPreferences,
      )

    function applyModelOptions() {
      const model =
        instance?.getModel()

      if (
        !model ||
        model.isDisposed()
      ) {
        return
      }

      model.updateOptions(
        modelOptions,
      )
    }

    applyModelOptions()

    const subscription =
      instance.onDidChangeModel(
        applyModelOptions,
      )

    return () => {
      subscription.dispose()
    }
  }, [
    instance,
    editorPreferences,
  ])

  return (
    <Editor
      {...props}
      theme={monacoTheme}
      options={options}
      onMount={handleMount}
    />
  )
}

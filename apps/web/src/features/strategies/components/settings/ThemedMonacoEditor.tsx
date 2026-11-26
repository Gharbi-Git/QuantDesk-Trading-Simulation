
import { useContext } from 'react'

import type {
  ComponentProps,
} from 'react'

import Editor from '@monaco-editor/react'

import {
  ResearchThemeContext,
} from './ResearchThemeContext'

import {
  resolveMonacoTheme,
} from '../../types/preferences'

type Props = ComponentProps<typeof Editor>

export function ThemedMonacoEditor(
  props: Props,
) {
  const theme = useContext(
    ResearchThemeContext,
  )

  const monacoTheme = resolveMonacoTheme(
    theme,
    props.theme ?? 'vs-dark',
  )

  return (
    <Editor
      {...props}
      theme={monacoTheme}
    />
  )
}

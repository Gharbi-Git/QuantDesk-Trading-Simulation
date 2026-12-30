import type { Monaco } from '@monaco-editor/react'

// The programmatic Monaco colors mirror app/styles/globals.css (Nocturne).
// The Studio CSS uses the actual global CSS custom properties directly.
export const quantdeskIdentity = {
  background: '#09080d',
  panel: '#19141c',
  foreground: '#f5efe9',
  accent: '#dec18b',
  muted: '#998b97',
  border: '#3d303b',
  borderStrong: '#6b4e56',
  selection: '#503145',
} as const

export function registerResearchMonacoTheme(monaco: Monaco): void {
  monaco.editor.defineTheme('quantdesk-research', {
    base: 'vs-dark',
    inherit: true,
    rules: [],
    colors: {
      'editor.background': quantdeskIdentity.background,
      'editor.foreground': quantdeskIdentity.foreground,
      'editorLineNumber.foreground': quantdeskIdentity.muted,
      'editorLineNumber.activeForeground': quantdeskIdentity.foreground,
      'editorCursor.foreground': quantdeskIdentity.accent,
      'editor.lineHighlightBackground': '#ffffff07',
      'editor.selectionBackground': quantdeskIdentity.selection,
      'editorIndentGuide.background1': quantdeskIdentity.border,
      'editorIndentGuide.activeBackground1': quantdeskIdentity.borderStrong,
      'editorWidget.background': quantdeskIdentity.panel,
      'editorWidget.border': quantdeskIdentity.border,
    },
  })
}

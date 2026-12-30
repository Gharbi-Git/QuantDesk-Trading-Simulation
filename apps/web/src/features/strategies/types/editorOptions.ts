
import type {
  editor,
} from 'monaco-editor'

import {
  resolveEditorFont,
} from './preferences'

import type {
  EditorPreferences,
} from './preferences'

export function buildEditorOptions(
  preferences: EditorPreferences,
  base: editor.IStandaloneEditorConstructionOptions = {},
): editor.IStandaloneEditorConstructionOptions {
  return {
    // Preserve existing editor options.

    ...base,

    // Typography.

    fontFamily: resolveEditorFont(
      preferences.fontFamily,
    ),

    fontSize: preferences.fontSize,
    lineHeight: preferences.lineHeight,
    fontLigatures: preferences.fontLigatures,

    // Editor layout.

    minimap: {
      ...base.minimap,
      enabled: preferences.minimap,
    },

    lineNumbers:
      preferences.lineNumbers
        ? 'on'
        : 'off',

    wordWrap:
      preferences.wordWrap
        ? 'on'
        : 'off',

    // Indentation.

    tabSize: preferences.tabSize,
    insertSpaces: preferences.insertSpaces,

    detectIndentation: false,

    autoIndent: preferences.autoIndent,

    // Cursor.

    cursorStyle: preferences.cursorStyle,
    cursorBlinking: preferences.cursorBlinking,

    // Code readability.

    renderWhitespace:
      preferences.renderWhitespace,

    guides: {
      ...base.guides,

      indentation:
        preferences.indentationGuides,
    },

    bracketPairColorization: {
      ...base.bracketPairColorization,

      enabled:
        preferences.bracketPairColorization,
    },
  }
}

export function buildModelOptions(
  preferences: EditorPreferences,
): editor.ITextModelUpdateOptions {
  return {
    tabSize: preferences.tabSize,

    indentSize: preferences.tabSize,

    insertSpaces:
      preferences.insertSpaces,
  }
}

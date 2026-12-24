import { quantdeskIdentity } from '../../../app/styles/quantdeskIdentity'
import { normalizeShortcutOverrides } from './shortcutPreferences'
import type { ShortcutOverrides } from './shortcutPreferences'

import {
  defaultFilesPreferences,
  normalizeFilesPreferences,
} from './filesPreferences'

import type { FilesPreferences } from './filesPreferences'


export type ResearchTheme =
  | 'graphite'
  | 'dark'
  | 'light'
  | 'high-contrast'

export const FONT_FAMILIES = [
  'Cascadia Code',
  'Consolas',
  'JetBrains Mono',
  'Fira Code',
  'Courier New',
] as const

export const CURSOR_STYLES = [
  'line',
  'block',
  'underline',
] as const

export const CURSOR_BLINKING = [
  'blink',
  'smooth',
  'phase',
  'expand',
  'solid',
] as const

export const WHITESPACE_MODES = [
  'none',
  'boundary',
  'selection',
  'trailing',
  'all',
] as const

export const AUTO_INDENT_MODES = [
  'none',
  'keep',
  'brackets',
  'advanced',
  'full',
] as const

export const TAB_SIZES = [2, 4, 8] as const

export type EditorPreferences = {
  fontFamily: typeof FONT_FAMILIES[number]
  fontSize: number
  lineHeight: number
  fontLigatures: boolean

  minimap: boolean
  lineNumbers: boolean
  wordWrap: boolean

  tabSize: typeof TAB_SIZES[number]
  insertSpaces: boolean
  autoIndent: typeof AUTO_INDENT_MODES[number]

  cursorStyle: typeof CURSOR_STYLES[number]
  cursorBlinking: typeof CURSOR_BLINKING[number]

  renderWhitespace: typeof WHITESPACE_MODES[number]
  indentationGuides: boolean
  bracketPairColorization: boolean
}

export type ResearchPreferences = {
  theme: ResearchTheme
  editor: EditorPreferences
  shortcuts: ShortcutOverrides
  files: FilesPreferences
}

type StorageService = Pick<
  Storage,
  'getItem' | 'setItem'
>

export const RESEARCH_THEMES = [
  {
    id: 'graphite',
    label: 'QuantDesk Nocturne',
    description: 'The platform’s warm gold and wine identity.',
    background: quantdeskIdentity.background,
    panel: quantdeskIdentity.panel,
    foreground: quantdeskIdentity.foreground,
    accent: quantdeskIdentity.accent,
  },
  {
    id: 'dark',
    label: 'Dark',
    description: 'Deep neutral colors for focused editing.',
    background: '#111317',
    panel: '#23262b',
    foreground: '#e1e4e8',
    accent: '#81b2e0',
  },
  {
    id: 'light',
    label: 'Light',
    description: 'A bright and clean research workspace.',
    background: '#ffffff',
    panel: '#e7e9ed',
    foreground: '#26313d',
    accent: '#315b92',
  },
  {
    id: 'high-contrast',
    label: 'High Contrast',
    description: 'Strong visual separation and contrast.',
    background: '#000000',
    panel: '#222222',
    foreground: '#ffffff',
    accent: '#ffff00',
  },
] as const

export function defaultEditorPreferences():
  EditorPreferences {
  return {
    fontFamily: 'Cascadia Code',
    fontSize: 14,
    lineHeight: 23,
    fontLigatures: false,

    minimap: false,
    lineNumbers: true,
    wordWrap: false,

    tabSize: 4,
    insertSpaces: true,
    autoIndent: 'full',

    cursorStyle: 'line',
    cursorBlinking: 'blink',

    renderWhitespace: 'none',
    indentationGuides: true,
    bracketPairColorization: true,
  }
}

export function defaultResearchPreferences():
  ResearchPreferences {
  return {
    theme: 'graphite',
    editor: defaultEditorPreferences(),
    shortcuts: {},
    files: defaultFilesPreferences(),
  }
}

function asRecord(
  value: unknown,
): Record<string, unknown> {
  return value &&
    typeof value === 'object' &&
    !Array.isArray(value)
    ? value as Record<string, unknown>
    : {}
}

function booleanValue(
  value: unknown,
  fallback: boolean,
): boolean {
  return typeof value === 'boolean'
    ? value
    : fallback
}

function integerValue(
  value: unknown,
  minimum: number,
  maximum: number,
  fallback: number,
): number {
  if (
    typeof value !== 'number' ||
    !Number.isFinite(value)
  ) {
    return fallback
  }

  return Math.min(
    maximum,
    Math.max(
      minimum,
      Math.round(value),
    ),
  )
}

function enumValue<T extends string | number>(
  value: unknown,
  allowed: readonly T[],
  fallback: T,
): T {
  return allowed.includes(value as T)
    ? value as T
    : fallback
}

export function isResearchTheme(
  value: unknown,
): value is ResearchTheme {
  return RESEARCH_THEMES.some(
    (theme) => theme.id === value,
  )
}

export function normalizeEditorPreferences(
  value: unknown,
): EditorPreferences {
  const raw = asRecord(value)
  const defaults = defaultEditorPreferences()

  const fontSize = integerValue(
    raw.fontSize,
    10,
    28,
    defaults.fontSize,
  )

  const lineHeight = Math.max(
    fontSize + 2,
    integerValue(
      raw.lineHeight,
      16,
      48,
      defaults.lineHeight,
    ),
  )

  return {
    fontFamily: enumValue(
      raw.fontFamily,
      FONT_FAMILIES,
      defaults.fontFamily,
    ),

    fontSize,
    lineHeight,

    fontLigatures: booleanValue(
      raw.fontLigatures,
      defaults.fontLigatures,
    ),

    minimap: booleanValue(
      raw.minimap,
      defaults.minimap,
    ),

    lineNumbers: booleanValue(
      raw.lineNumbers,
      defaults.lineNumbers,
    ),

    wordWrap: booleanValue(
      raw.wordWrap,
      defaults.wordWrap,
    ),

    tabSize: enumValue(
      raw.tabSize,
      TAB_SIZES,
      defaults.tabSize,
    ),

    insertSpaces: booleanValue(
      raw.insertSpaces,
      defaults.insertSpaces,
    ),

    autoIndent: enumValue(
      raw.autoIndent,
      AUTO_INDENT_MODES,
      defaults.autoIndent,
    ),

    cursorStyle: enumValue(
      raw.cursorStyle,
      CURSOR_STYLES,
      defaults.cursorStyle,
    ),

    cursorBlinking: enumValue(
      raw.cursorBlinking,
      CURSOR_BLINKING,
      defaults.cursorBlinking,
    ),

    renderWhitespace: enumValue(
      raw.renderWhitespace,
      WHITESPACE_MODES,
      defaults.renderWhitespace,
    ),

    indentationGuides: booleanValue(
      raw.indentationGuides,
      defaults.indentationGuides,
    ),

    bracketPairColorization: booleanValue(
      raw.bracketPairColorization,
      defaults.bracketPairColorization,
    ),
  }
}

export function normalizeResearchPreferences(
  value: unknown,
): ResearchPreferences {
  const raw = asRecord(value)

  return {
    theme: isResearchTheme(raw.theme)
      ? raw.theme
      : 'graphite',

    editor: normalizeEditorPreferences(raw.editor),
    shortcuts: normalizeShortcutOverrides(raw.shortcuts),
    files: normalizeFilesPreferences(raw.files),
  }
}

export function mergeEditorPreferences(
  current: ResearchPreferences,
  patch: Partial<EditorPreferences>,
): ResearchPreferences {
  return normalizeResearchPreferences({
    ...current,

    editor: {
      ...current.editor,
      ...patch,
    },
  })
}

export function preferencesKey(
  ownerId: string,
): string {
  return `quantdesk.research.preferences.v1:${ownerId}`
}

export function loadResearchPreferences(
  storage: StorageService,
  ownerId: string,
): ResearchPreferences {
  try {
    const raw = storage.getItem(
      preferencesKey(ownerId),
    )

    if (!raw) {
      return defaultResearchPreferences()
    }

    const parsed = JSON.parse(raw)

    if (parsed?.version !== 1) {
      return defaultResearchPreferences()
    }

    return normalizeResearchPreferences(
      parsed.preferences,
    )
  } catch {
    return defaultResearchPreferences()
  }
}

export function saveResearchPreferences(
  storage: StorageService,
  ownerId: string,
  preferences: ResearchPreferences,
): boolean {
  try {
    storage.setItem(
      preferencesKey(ownerId),
      JSON.stringify({
        version: 1,
        preferences:
          normalizeResearchPreferences(
            preferences,
          ),
      }),
    )

    return true
  } catch {
    return false
  }
}

export function resolveMonacoTheme(
  theme: ResearchTheme,
  graphiteTheme: string,
): string {
  switch (theme) {
    case 'graphite':
      return graphiteTheme

    case 'dark':
      return 'vs-dark'

    case 'light':
      return 'vs'

    case 'high-contrast':
      return 'hc-black'
  }
}

export function resolveEditorFont(
  family: EditorPreferences['fontFamily'],
): string {
  return `"${family}", "Cascadia Code", Consolas, monospace`
}

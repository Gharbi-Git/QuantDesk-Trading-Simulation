import { describe, expect, it } from 'vitest'

import {
  defaultEditorPreferences,
  defaultResearchPreferences,
  isResearchTheme,
  loadResearchPreferences,
  mergeEditorPreferences,
  normalizeEditorPreferences,
  normalizeResearchPreferences,
  preferencesKey,
  RESEARCH_THEMES,
  resolveMonacoTheme,
  saveResearchPreferences,
} from '../types/preferences'

import type { ResearchTheme } from '../types/preferences'

import {
  buildEditorOptions,
  buildModelOptions,
} from '../types/editorOptions'

function memoryStorage() {
  const data = new Map<string, string>()

  return {
    getItem: (key: string) => data.get(key) ?? null,

    setItem: (key: string, value: string) => {
      data.set(key, value)
    },

    removeItem: (key: string) => {
      data.delete(key)
    },
  }
}

function withTheme(theme: ResearchTheme) {
  return {
    ...defaultResearchPreferences(),
    theme,
  }
}

// ----------------------------------------
// Research preference regression tests
// ----------------------------------------

describe('Research preferences', () => {
  it('defaults to the existing Graphite theme', () => {
    expect(defaultResearchPreferences().theme).toBe('graphite')
  })

  it('recognizes all supported theme identifiers', () => {
    for (const theme of RESEARCH_THEMES) {
      expect(isResearchTheme(theme.id)).toBe(true)

      expect(
        normalizeResearchPreferences({
          theme: theme.id,
        }),
      ).toEqual(withTheme(theme.id))
    }
  })

  it('normalizes unsupported theme values', () => {
    for (const value of [
      null,
      undefined,
      [],
      {},
      'dark',
      { theme: 'unsupported' },
      { theme: 123 },
    ]) {
      expect(normalizeResearchPreferences(value)).toEqual(
        defaultResearchPreferences(),
      )
    }
  })

  it('returns defaults when no preference exists', () => {
    expect(
      loadResearchPreferences(memoryStorage(), 'user-1'),
    ).toEqual(defaultResearchPreferences())
  })

  it('persists the selected theme', () => {
    const storage = memoryStorage()

    expect(
      saveResearchPreferences(
        storage,
        'user-1',
        withTheme('light'),
      ),
    ).toBe(true)

    expect(
      loadResearchPreferences(storage, 'user-1'),
    ).toEqual(withTheme('light'))
  })

  it('isolates preferences between accounts', () => {
    const storage = memoryStorage()

    saveResearchPreferences(
      storage,
      'user-1',
      withTheme('light'),
    )

    saveResearchPreferences(
      storage,
      'user-2',
      withTheme('dark'),
    )

    expect(
      loadResearchPreferences(storage, 'user-1'),
    ).toEqual(withTheme('light'))

    expect(
      loadResearchPreferences(storage, 'user-2'),
    ).toEqual(withTheme('dark'))

    expect(
      loadResearchPreferences(storage, 'user-3'),
    ).toEqual(defaultResearchPreferences())
  })

  it('recovers from malformed stored JSON', () => {
    const storage = memoryStorage()

    storage.setItem(
      preferencesKey('user-1'),
      '{invalid',
    )

    expect(
      loadResearchPreferences(storage, 'user-1'),
    ).toEqual(defaultResearchPreferences())
  })

  it('rejects unsupported storage versions', () => {
    const storage = memoryStorage()

    storage.setItem(
      preferencesKey('user-1'),
      JSON.stringify({
        version: 999,
        preferences: withTheme('light'),
      }),
    )

    expect(
      loadResearchPreferences(storage, 'user-1'),
    ).toEqual(defaultResearchPreferences())
  })

  it('recovers when preference storage cannot be read', () => {
    const storage = {
      getItem: () => {
        throw new Error('Storage unavailable')
      },

      setItem: () => {},
    }

    expect(
      loadResearchPreferences(storage, 'user-1'),
    ).toEqual(defaultResearchPreferences())
  })

  it('reports preference storage failures', () => {
    const storage = {
      getItem: () => null,

      setItem: () => {
        throw new Error('Storage quota exceeded')
      },
    }

    expect(
      saveResearchPreferences(
        storage,
        'user-1',
        withTheme('dark'),
      ),
    ).toBe(false)
  })
})

// ----------------------------------------
// Monaco theme resolution
// ----------------------------------------

describe('Monaco theme resolution', () => {
  it('preserves the custom Graphite theme', () => {
    expect(
      resolveMonacoTheme('graphite', 'quantdesk-graphite'),
    ).toBe('quantdesk-graphite')
  })

  it('maps the remaining themes to Monaco themes', () => {
    expect(
      resolveMonacoTheme('dark', 'quantdesk-graphite'),
    ).toBe('vs-dark')

    expect(
      resolveMonacoTheme('light', 'quantdesk-graphite'),
    ).toBe('vs')

    expect(
      resolveMonacoTheme(
        'high-contrast',
        'quantdesk-graphite',
      ),
    ).toBe('hc-black')
  })
})

// ----------------------------------------
// Editor preference tests
// ----------------------------------------

describe('Editor preferences', () => {
  it('provides the expected editor defaults', () => {
    expect(defaultEditorPreferences()).toEqual({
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
    })
  })

  it('migrates old theme-only preferences', () => {
    const storage = memoryStorage()

    storage.setItem(
      preferencesKey('user-1'),
      JSON.stringify({
        version: 1,
        preferences: {
          theme: 'light',
        },
      }),
    )

    expect(
      loadResearchPreferences(storage, 'user-1'),
    ).toEqual(withTheme('light'))
  })

  it('normalizes invalid editor setting values', () => {
    expect(
      normalizeEditorPreferences({
        fontFamily: 'unsupported',
        fontSize: 'large',
        fontLigatures: 'true',
        minimap: 1,
        tabSize: 99,
        autoIndent: 'invalid',
        cursorStyle: 'invalid',
        cursorBlinking: 'invalid',
        renderWhitespace: 'invalid',
      }),
    ).toEqual(defaultEditorPreferences())
  })

  it('constrains font size and line-height ranges', () => {
    const small = normalizeEditorPreferences({
      fontSize: -100,
      lineHeight: 100,
    })

    expect(small.fontSize).toBe(10)
    expect(small.lineHeight).toBe(48)

    const large = normalizeEditorPreferences({
      fontSize: 100,
      lineHeight: 3,
    })

    expect(large.fontSize).toBe(28)
    expect(large.lineHeight).toBe(30)
  })

  it('maintains adequate line height and rejects nonfinite values', () => {
    const normalized = normalizeEditorPreferences({
      fontSize: 24,
      lineHeight: 16,
    })

    expect(normalized.lineHeight).toBe(26)

    expect(
      normalizeEditorPreferences({
        fontSize: NaN,
        lineHeight: Infinity,
      }),
    ).toEqual(defaultEditorPreferences())
  })

  it('persists customized editor preferences', () => {
    const storage = memoryStorage()

    const preferences = mergeEditorPreferences(
      withTheme('dark'),
      {
        fontFamily: 'JetBrains Mono',
        fontSize: 18,
        lineHeight: 28,
        fontLigatures: true,

        minimap: true,
        lineNumbers: false,
        wordWrap: true,

        tabSize: 2,
        insertSpaces: false,
        autoIndent: 'advanced',

        cursorStyle: 'block',
        cursorBlinking: 'smooth',

        renderWhitespace: 'all',
        indentationGuides: false,
        bracketPairColorization: false,
      },
    )

    expect(
      saveResearchPreferences(
        storage,
        'user-1',
        preferences,
      ),
    ).toBe(true)

    expect(
      loadResearchPreferences(storage, 'user-1'),
    ).toEqual(preferences)
  })

  it('merges editor changes without resetting other preferences', () => {
    const initial = mergeEditorPreferences(
      withTheme('light'),
      {
        fontSize: 18,
        minimap: true,
      },
    )

    const updated = mergeEditorPreferences(initial, {
      wordWrap: true,
    })

    expect(updated.theme).toBe('light')
    expect(updated.editor.fontSize).toBe(18)
    expect(updated.editor.minimap).toBe(true)
    expect(updated.editor.wordWrap).toBe(true)

    expect(initial.editor.wordWrap).toBe(false)
  })

  it('restores editor defaults without changing the selected theme', () => {
    const customized = mergeEditorPreferences(
      withTheme('high-contrast'),
      {
        fontSize: 20,
        minimap: true,
        cursorStyle: 'block',
      },
    )

    const restored = mergeEditorPreferences(
      customized,
      defaultEditorPreferences(),
    )

    expect(restored.theme).toBe('high-contrast')

    expect(restored.editor).toEqual(
      defaultEditorPreferences(),
    )
  })
})

// ----------------------------------------
// Monaco configuration tests
// ----------------------------------------

describe('Monaco editor options', () => {
  it('maps preferences while preserving unrelated editor options', () => {
    const preferences = normalizeEditorPreferences({
      fontFamily: 'Consolas',
      fontSize: 18,
      lineHeight: 28,
      fontLigatures: true,

      minimap: true,
      lineNumbers: false,
      wordWrap: true,

      tabSize: 2,
      insertSpaces: false,
      autoIndent: 'advanced',

      cursorStyle: 'block',
      cursorBlinking: 'solid',

      renderWhitespace: 'all',
      indentationGuides: false,
      bracketPairColorization: false,
    })

    const options = buildEditorOptions(preferences, {
      automaticLayout: true,
      readOnly: false,

      padding: {
        top: 12,
      },

      minimap: {
        enabled: false,
        scale: 2,
      },

      guides: {
        bracketPairs: true,
      },
    })

    expect(options).toMatchObject({
      automaticLayout: true,
      readOnly: false,

      padding: {
        top: 12,
      },

      fontSize: 18,
      lineHeight: 28,
      fontLigatures: true,

      minimap: {
        enabled: true,
        scale: 2,
      },

      lineNumbers: 'off',
      wordWrap: 'on',

      tabSize: 2,
      insertSpaces: false,
      detectIndentation: false,
      autoIndent: 'advanced',

      cursorStyle: 'block',
      cursorBlinking: 'solid',

      renderWhitespace: 'all',

      guides: {
        indentation: false,
        bracketPairs: true,
      },

      bracketPairColorization: {
        enabled: false,
      },
    })

    expect(options.fontFamily).toContain('Consolas')
  })

  it('maps indentation preferences to the shared document model', () => {
    const preferences = normalizeEditorPreferences({
      tabSize: 8,
      insertSpaces: false,
    })

    expect(buildModelOptions(preferences)).toEqual({
      tabSize: 8,
      indentSize: 8,
      insertSpaces: false,
    })
  })
})
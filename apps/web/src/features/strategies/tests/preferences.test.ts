
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  defaultResearchPreferences,
  isResearchTheme,
  loadResearchPreferences,
  normalizeResearchPreferences,
  preferencesKey,
  RESEARCH_THEMES,
  resolveMonacoTheme,
  saveResearchPreferences,
} from '../types/preferences'

function memoryStorage() {
  const data = new Map<string, string>()

  return {
    getItem: (key: string) =>
      data.get(key) ?? null,

    setItem: (key: string, value: string) => {
      data.set(key, value)
    },

    removeItem: (key: string) => {
      data.delete(key)
    },
  }
}

describe('Research preferences', () => {
  it('defaults to the existing Graphite theme', () => {
    expect(
      defaultResearchPreferences(),
    ).toEqual({
      theme: 'graphite',
    })
  })

  it('recognizes all supported theme identifiers', () => {
    for (const theme of RESEARCH_THEMES) {
      expect(
        isResearchTheme(theme.id),
      ).toBe(true)

      expect(
        normalizeResearchPreferences({
          theme: theme.id,
        }),
      ).toEqual({
        theme: theme.id,
      })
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
      expect(
        normalizeResearchPreferences(value),
      ).toEqual({
        theme: 'graphite',
      })
    }
  })

  it('returns the default theme when no preference exists', () => {
    const storage = memoryStorage()

    expect(
      loadResearchPreferences(
        storage,
        'user-1',
      ),
    ).toEqual({
      theme: 'graphite',
    })
  })

  it('persists the selected theme', () => {
    const storage = memoryStorage()

    expect(
      saveResearchPreferences(
        storage,
        'user-1',
        {
          theme: 'light',
        },
      ),
    ).toBe(true)

    expect(
      loadResearchPreferences(
        storage,
        'user-1',
      ),
    ).toEqual({
      theme: 'light',
    })
  })

  it('isolates preferences between different accounts', () => {
    const storage = memoryStorage()

    saveResearchPreferences(
      storage,
      'user-1',
      { theme: 'light' },
    )

    saveResearchPreferences(
      storage,
      'user-2',
      { theme: 'dark' },
    )

    expect(
      loadResearchPreferences(
        storage,
        'user-1',
      ),
    ).toEqual({
      theme: 'light',
    })

    expect(
      loadResearchPreferences(
        storage,
        'user-2',
      ),
    ).toEqual({
      theme: 'dark',
    })

    expect(
      loadResearchPreferences(
        storage,
        'user-3',
      ),
    ).toEqual({
      theme: 'graphite',
    })
  })

  it('recovers from malformed stored JSON', () => {
    const storage = memoryStorage()

    storage.setItem(
      preferencesKey('user-1'),
      '{invalid',
    )

    expect(
      loadResearchPreferences(
        storage,
        'user-1',
      ),
    ).toEqual({
      theme: 'graphite',
    })
  })

  it('rejects unsupported storage versions', () => {
    const storage = memoryStorage()

    storage.setItem(
      preferencesKey('user-1'),
      JSON.stringify({
        version: 999,
        preferences: {
          theme: 'light',
        },
      }),
    )

    expect(
      loadResearchPreferences(
        storage,
        'user-1',
      ),
    ).toEqual({
      theme: 'graphite',
    })
  })

  it('recovers when preference storage cannot be read', () => {
    const storage = {
      getItem: () => {
        throw new Error('Storage unavailable')
      },

      setItem: () => {},
    }

    expect(
      loadResearchPreferences(
        storage,
        'user-1',
      ),
    ).toEqual({
      theme: 'graphite',
    })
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
        { theme: 'dark' },
      ),
    ).toBe(false)
  })
})

describe('Monaco theme resolution', () => {
  it('preserves the existing custom Graphite theme', () => {
    expect(
      resolveMonacoTheme(
        'graphite',
        'quantdesk-graphite',
      ),
    ).toBe('quantdesk-graphite')
  })

  it('maps the remaining themes to Monaco themes', () => {
    expect(
      resolveMonacoTheme(
        'dark',
        'quantdesk-graphite',
      ),
    ).toBe('vs-dark')

    expect(
      resolveMonacoTheme(
        'light',
        'quantdesk-graphite',
      ),
    ).toBe('vs')

    expect(
      resolveMonacoTheme(
        'high-contrast',
        'quantdesk-graphite',
      ),
    ).toBe('hc-black')
  })
})

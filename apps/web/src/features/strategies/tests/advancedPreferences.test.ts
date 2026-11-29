import { describe, expect, it } from 'vitest'

import {
  captureCustomShortcut,
  getShortcutLabel,
  normalizeShortcutBinding,
  normalizeShortcutOverrides,
  resolveConfiguredShortcut,
  updateShortcutOverride,
  validateShortcutBinding,
} from '../types/shortcutPreferences'

import {
  defaultFilesPreferences,
  normalizeFilesPreferences,
} from '../types/filesPreferences'

import {
  defaultResearchPreferences,
  loadResearchPreferences,
  mergeEditorPreferences,
  normalizeResearchPreferences,
  saveResearchPreferences,
} from '../types/preferences'

import {
  exportResearchPreferences,
  importResearchPreferences,
  MAX_PREFERENCES_FILE_SIZE,
} from '../types/preferencesTransfer'

function keyEvent(
  key: string,
  modifiers: Partial<KeyboardEvent> = {},
): KeyboardEvent {
  return {
    key,
    altKey: false,
    shiftKey: false,
    ctrlKey: false,
    metaKey: false,
    repeat: false,
    isComposing: false,
    getModifierState: () => false,
    ...modifiers,
  } as unknown as KeyboardEvent
}

function customKey(key: string) {
  return keyEvent(key, {
    altKey: true,
    shiftKey: true,
  })
}

function memoryStorage() {
  const data = new Map<string, string>()

  return {
    getItem: (key: string) =>
      data.get(key) ?? null,

    setItem: (key: string, value: string) => {
      data.set(key, value)
    },
  }
}

describe('Custom keyboard shortcuts', () => {
  it('captures supported custom shortcuts', () => {
    expect(
      captureCustomShortcut(customKey('u')),
    ).toBe('Alt+Shift+U')
  })

  it('rejects unsupported and native editing combinations', () => {
    expect(
      captureCustomShortcut(keyEvent('s', {
        ctrlKey: true,
      })),
    ).toBeNull()

    expect(
      captureCustomShortcut(keyEvent('z', {
        ctrlKey: true,
      })),
    ).toBeNull()

    expect(
      captureCustomShortcut(customKey('Enter')),
    ).toBeNull()
  })

  it('normalizes shortcut formatting', () => {
    expect(
      normalizeShortcutBinding('alt + shift + u'),
    ).toBe('Alt+Shift+U')

    expect(
      normalizeShortcutBinding('Ctrl+S'),
    ).toBeNull()

    expect(
      normalizeShortcutBinding(null),
    ).toBeNull()
  })

  it('detects duplicate custom shortcuts', () => {
    const overrides = updateShortcutOverride(
      {},
      'split-right',
      'Alt+Shift+U',
    )

    expect(
      validateShortcutBinding(
        'split-down',
        'Alt+Shift+U',
        overrides,
      ),
    ).not.toBeNull()
  })

  it('protects another command reserved default shortcut', () => {
    expect(
      validateShortcutBinding(
        'split-right',
        'Alt+Shift+P',
        {},
      ),
    ).not.toBeNull()
  })

  it('replaces original bindings when an action is customized', () => {
    const overrides = updateShortcutOverride(
      {},
      'save',
      'Alt+Shift+S',
    )

    expect(
      resolveConfiguredShortcut(
        customKey('S'),
        overrides,
      ),
    ).toBe('save')

    expect(
      resolveConfiguredShortcut(
        keyEvent('s', {
          ctrlKey: true,
        }),
        overrides,
      ),
    ).toBeNull()
  })

  it('preserves unrelated default shortcuts', () => {
    const overrides = updateShortcutOverride(
      {},
      'split-right',
      'Alt+Shift+U',
    )

    expect(
      resolveConfiguredShortcut(
        keyEvent('s', {
          ctrlKey: true,
        }),
        overrides,
      ),
    ).toBe('save')
  })

  it('restores original shortcuts when an override is removed', () => {
    const customized = updateShortcutOverride(
      {},
      'save',
      'Alt+Shift+S',
    )

    expect(
      getShortcutLabel('save', customized),
    ).toBe('Alt+Shift+S')

    const restored = updateShortcutOverride(
      customized,
      'save',
      null,
    )

    expect(restored).toEqual({})

    expect(
      resolveConfiguredShortcut(
        keyEvent('s', {
          ctrlKey: true,
        }),
        restored,
      ),
    ).toBe('save')
  })

  it('discards invalid, unknown and conflicting stored overrides', () => {
    expect(
      normalizeShortcutOverrides({
        'split-right': 'Alt+Shift+U',
        'split-down': 'Alt+Shift+U',
        'toggle-pin': 'Ctrl+Z',
        unknown: 'Alt+Shift+Q',
      }),
    ).toEqual({
      'split-right': 'Alt+Shift+U',
    })
  })
})

describe('Autosave preferences', () => {
  it('preserves the original 700 ms autosave defaults', () => {
    expect(
      defaultFilesPreferences(),
    ).toEqual({
      enabled: true,
      delayMs: 700,
    })
  })

  it('recovers from invalid stored values', () => {
    expect(
      normalizeFilesPreferences({
        enabled: 'false',
        delayMs: NaN,
      }),
    ).toEqual(
      defaultFilesPreferences(),
    )

    expect(
      normalizeFilesPreferences(null),
    ).toEqual(
      defaultFilesPreferences(),
    )
  })

  it('constrains autosave delay to supported limits', () => {
    expect(
      normalizeFilesPreferences({
        delayMs: -10,
      }).delayMs,
    ).toBe(250)

    expect(
      normalizeFilesPreferences({
        delayMs: 99999,
      }).delayMs,
    ).toBe(5000)
  })

  it('preserves disabled autosave and customized delay', () => {
    expect(
      normalizeFilesPreferences({
        enabled: false,
        delayMs: 1500,
      }),
    ).toEqual({
      enabled: false,
      delayMs: 1500,
    })
  })
})

describe('Preferences import and export', () => {
  it('discards a retired terminal override without losing valid shortcuts', () => {
    const overrides = normalizeShortcutOverrides({
      terminal: 'Alt+Shift+U',
      'split-right': 'Alt+Shift+U',
      save: 'Alt+Shift+S',
    })

    expect(overrides).toEqual({
      'split-right': 'Alt+Shift+U',
      save: 'Alt+Shift+S',
    })

    expect(
      resolveConfiguredShortcut(customKey('u'), overrides),
    ).toBe('split-right')

    expect(
      resolveConfiguredShortcut(customKey('s'), overrides),
    ).toBe('save')
  })

  it('imports and exports legacy preferences without the retired terminal action', () => {
    const imported = importResearchPreferences(JSON.stringify({
      version: 1,
      preferences: {
        theme: 'light',
        shortcuts: {
          terminal: 'Alt+Shift+U',
          save: 'Alt+Shift+S',
        },
      },
    }))

    expect(imported.theme).toBe('light')

    expect(imported.shortcuts).toEqual({
      save: 'Alt+Shift+S',
    })

    expect(
      resolveConfiguredShortcut(
        customKey('u'),
        imported.shortcuts,
      ),
    ).toBeNull()

    expect(
      JSON.parse(
        exportResearchPreferences(imported),
      ).preferences.shortcuts,
    ).toEqual({
      save: 'Alt+Shift+S',
    })
  })

  it('round-trips all preference categories', () => {
    const original =
      normalizeResearchPreferences({
        theme: 'dark',

        editor: {
          fontSize: 20,
          minimap: true,
          tabSize: 2,
        },

        files: {
          enabled: false,
          delayMs: 1200,
        },

        shortcuts: {
          'split-right': 'Alt+Shift+U',
        },
      })

    const exported =
      exportResearchPreferences(original)

    expect(
      importResearchPreferences(exported),
    ).toEqual(original)
  })

  it('imports legacy theme-only preferences', () => {
    const imported =
      importResearchPreferences(
        JSON.stringify({
          version: 1,
          preferences: {
            theme: 'light',
          },
        }),
      )

    expect(imported).toEqual({
      ...defaultResearchPreferences(),
      theme: 'light',
    })
  })

  it('rejects malformed JSON and unsupported versions', () => {
    expect(() =>
      importResearchPreferences('{bad'),
    ).toThrow()

    expect(() =>
      importResearchPreferences(
        JSON.stringify({
          version: 999,
          preferences: {
            theme: 'dark',
          },
        }),
      ),
    ).toThrow()
  })

  it('rejects oversized preference files', () => {
    expect(() =>
      importResearchPreferences(
        ' '.repeat(
          MAX_PREFERENCES_FILE_SIZE + 1,
        ),
      ),
    ).toThrow()
  })

  it('rejects files without recognized settings', () => {
    expect(() =>
      importResearchPreferences(
        JSON.stringify({
          version: 1,
          preferences: {
            unexpected: true,
          },
        }),
      ),
    ).toThrow()
  })
})

describe('Advanced preference integration', () => {
  it('persists advanced preferences independently between accounts', () => {
    const storage = memoryStorage()

    const customized =
      normalizeResearchPreferences({
        theme: 'dark',

        files: {
          enabled: false,
          delayMs: 2500,
        },

        shortcuts: {
          'split-right': 'Alt+Shift+U',
        },
      })

    expect(
      saveResearchPreferences(
        storage,
        'user-1',
        customized,
      ),
    ).toBe(true)

    expect(
      loadResearchPreferences(
        storage,
        'user-1',
      ),
    ).toEqual(customized)

    expect(
      loadResearchPreferences(
        storage,
        'user-2',
      ),
    ).toEqual(
      defaultResearchPreferences(),
    )
  })

  it('preserves keyboard and autosave settings during editor preference updates', () => {
    const original =
      normalizeResearchPreferences({
        theme: 'light',

        files: {
          enabled: false,
          delayMs: 2000,
        },

        shortcuts: {
          'split-right': 'Alt+Shift+U',
        },
      })

    const updated = mergeEditorPreferences(
      original,
      {
        fontSize: 22,
      },
    )

    expect(updated.editor.fontSize).toBe(22)
    expect(updated.theme).toBe('light')
    expect(updated.files).toEqual(original.files)
    expect(updated.shortcuts).toEqual(
      original.shortcuts,
    )
  })
})
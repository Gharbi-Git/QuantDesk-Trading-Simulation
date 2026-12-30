import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  BOTTOM_PANELS,
  normalizeBottomPanel,
  nextBottomPanel,
} from '../types/bottomPanel'

import {
  defaultSession,
  normalizeSession,
  saveSession,
  loadSession,
} from '../types/session'

import {
  rankPaletteItems,
  workbenchCommands,
} from '../types/commands'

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

describe('Execution bottom panel', () => {
  it('normalizes valid and invalid panel identifiers', () => {
    for (const panel of BOTTOM_PANELS) {
      expect(
        normalizeBottomPanel(panel),
      ).toBe(panel)
    }

    for (const invalid of [
      undefined,
      null,
      0,
      {},
      'terminal',
      'unknown',
    ]) {
      expect(
        normalizeBottomPanel(invalid),
      ).toBe('output')
    }
  })

  it('defaults to Output and restores old sessions safely', () => {
    expect(
      defaultSession([]).activeBottomPanel,
    ).toBe('output')

    const session = normalizeSession(
      {
        outputVisible: false,
        outputHeight: 260,
      },
      [],
    )

    expect(
      session.activeBottomPanel,
    ).toBe('output')

    expect(
      session.outputVisible,
    ).toBe(false)

    expect(
      session.outputHeight,
    ).toBe(260)
  })

  it('persists the selected view without leaking between projects or owners', () => {
    const storage = memoryStorage()

    for (const panel of BOTTOM_PANELS) {
      const session = {
        ...defaultSession([]),
        activeBottomPanel: panel,
      }

      expect(
        saveSession(
          storage,
          'owner-a',
          'project-a',
          session,
        ),
      ).toBe(true)

      expect(
        loadSession(
          storage,
          'owner-a',
          'project-a',
          [],
        ),
      ).toEqual(session)
    }

    expect(
      loadSession(
        storage,
        'owner-a',
        'project-b',
        [],
      ).activeBottomPanel,
    ).toBe('output')

    expect(
      loadSession(
        storage,
        'owner-b',
        'project-a',
        [],
      ).activeBottomPanel,
    ).toBe('output')
  })

  it('supports keyboard traversal and wraps at both ends', () => {
    expect(
      nextBottomPanel('output', 'ArrowRight'),
    ).toBe('problems')

    expect(
      nextBottomPanel('runs', 'ArrowRight'),
    ).toBe('output')

    expect(
      nextBottomPanel('output', 'ArrowLeft'),
    ).toBe('runs')

    expect(
      nextBottomPanel('results', 'ArrowLeft'),
    ).toBe('problems')

    expect(
      nextBottomPanel('results', 'Home'),
    ).toBe('output')

    expect(
      nextBottomPanel('output', 'End'),
    ).toBe('runs')

    expect(
      nextBottomPanel('output', 'Tab'),
    ).toBeNull()
  })

  it('exposes all four views as separate command palette actions', () => {
    for (const panel of BOTTOM_PANELS) {
      expect(
        rankPaletteItems(
          workbenchCommands,
          'show ' + panel,
        )[0]?.id,
      ).toBe('show-' + panel)
    }

    expect(
      rankPaletteItems(
        workbenchCommands,
        'Alt+J',
      )[0]?.id,
    ).toBe('output')
  })
})

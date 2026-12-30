
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  getAdjacentTab,
  rankPaletteItems,
  resolveWorkbenchShortcut,
  shouldBlockBrowserShortcut,
  workbenchCommands,
} from '../types/commands'

import type {
  PaletteItem,
} from '../types/commands'

function shortcut(
  key: string,
  modifiers: Partial<
    Pick<
      KeyboardEvent,
      'ctrlKey' | 'metaKey' |
      'altKey' | 'shiftKey'
    >
  > = {},
) {
  return resolveWorkbenchShortcut({
    key,
    ctrlKey: false,
    metaKey: false,
    altKey: false,
    shiftKey: false,
    ...modifiers,
  })
}

const files: PaletteItem[] = [
  {
    id: '1',
    label: 'main.py',
    detail: 'main.py',
  },
  {
    id: '2',
    label: 'signals.py',
    detail: 'strategies/signals.py',
  },
  {
    id: '3',
    label: 'pricing.py',
    detail: 'options/models/pricing.py',
  },
  {
    id: '4',
    label: 'test_signals.py',
    detail: 'tests/test_signals.py',
  },
]

// Command palette search

describe('Command palette search', () => {
  it('preserves the original order for an empty query', () => {
    expect(
      rankPaletteItems(files, ''),
    ).toEqual(files)
  })

  it('prioritizes exact filename matches', () => {
    const results = rankPaletteItems(
      files,
      'signals.py',
    )

    expect(results[0].id).toBe('2')
  })

  it('matches multiple case-insensitive keywords', () => {
    const results = rankPaletteItems(
      workbenchCommands,
      'TOGGLE OUTPUT',
    )

    expect(results[0].id).toBe('output')
  })

  it('searches nested folder paths', () => {
    const results = rankPaletteItems(
      files,
      'options models',
    )

    expect(
      results.map((item) => item.id),
    ).toEqual(['3'])
  })

  it('searches command shortcuts', () => {
    const results = rankPaletteItems(
      workbenchCommands,
      'Alt+J',
    )

    expect(results[0].id).toBe('output')
  })

  it('returns no results for unmatched queries', () => {
    expect(
      rankPaletteItems(
        files,
        'nonexistent',
      ),
    ).toEqual([])
  })

  it('does not mutate the original item order', () => {
    const before = files.map(
      (file) => file.id,
    )

    rankPaletteItems(
      files,
      'pricing',
    )

    expect(
      files.map((file) => file.id),
    ).toEqual(before)
  })
})

// Workbench keyboard shortcuts

describe('Workbench keyboard shortcuts', () => {
  it('supports saving with Ctrl or Command', () => {
    expect(
      shortcut('s', {
        ctrlKey: true,
      }),
    ).toBe('save')

    expect(
      shortcut('s', {
        metaKey: true,
      }),
    ).toBe('save')
  })

  it('supports command palette shortcuts', () => {
    expect(
      shortcut('P', {
        ctrlKey: true,
        shiftKey: true,
      }),
    ).toBe('commands')

    expect(
      shortcut('P', {
        altKey: true,
        shiftKey: true,
      }),
    ).toBe('commands')
  })

  it('supports quick open and workspace search', () => {
    expect(
      shortcut('p', {
        altKey: true,
      }),
    ).toBe('quick-open')

    expect(
      shortcut('F', {
        ctrlKey: true,
        shiftKey: true,
      }),
    ).toBe('search')

    expect(
      shortcut('F', {
        altKey: true,
        shiftKey: true,
      }),
    ).toBe('search')
  })

  it('supports workbench layout commands', () => {
    expect(
      shortcut('b', {
        altKey: true,
      }),
    ).toBe('sidebar')

    expect(
      shortcut('j', {
        altKey: true,
      }),
    ).toBe('output')

    expect(
      shortcut('Z', {
        altKey: true,
        shiftKey: true,
      }),
    ).toBe('focus')
  })

  it('does not map browser-reserved shortcuts to workbench actions', () => {
    expect(
      shortcut('w', {
        ctrlKey: true,
      }),
    ).toBeNull()

    expect(
      shortcut('Tab', {
        ctrlKey: true,
      }),
    ).toBeNull()

    expect(
      shortcut('j', {
        ctrlKey: true,
      }),
    ).toBeNull()

    expect(
      shortcut('p', {
        ctrlKey: true,
      }),
    ).toBeNull()
  })

  it('rejects unsupported modifier combinations', () => {
    expect(
      shortcut('s'),
    ).toBeNull()

    expect(
      shortcut('p', {
        ctrlKey: true,
        altKey: true,
      }),
    ).toBeNull()
  })
})

// Editor tab navigation

describe('Editor tab navigation', () => {
  it('cycles tabs and wraps in both directions', () => {
    const tabs = ['a', 'b', 'c']

    expect(
      getAdjacentTab(
        tabs,
        'a',
        'next',
      ),
    ).toBe('b')

    expect(
      getAdjacentTab(
        tabs,
        'c',
        'next',
      ),
    ).toBe('a')

    expect(
      getAdjacentTab(
        tabs,
        'a',
        'previous',
      ),
    ).toBe('c')

    expect(
      getAdjacentTab(
        tabs,
        'b',
        'previous',
      ),
    ).toBe('a')
  })

  it('handles empty and missing active tabs', () => {
    expect(
      getAdjacentTab(
        [],
        null,
        'next',
      ),
    ).toBeNull()

    expect(
      getAdjacentTab(
        ['a', 'b'],
        null,
        'next',
      ),
    ).toBe('a')

    expect(
      getAdjacentTab(
        ['a', 'b'],
        'deleted',
        'previous',
      ),
    ).toBe('b')
  })
})

// Research Studio keyboard protection

describe('Research Studio keyboard protection', () => {
  it('navigates tabs using Alt and arrow keys', () => {
    expect(
      shortcut('ArrowRight', {
        altKey: true,
      }),
    ).toBe('next-tab')

    expect(
      shortcut('ArrowLeft', {
        altKey: true,
      }),
    ).toBe('previous-tab')
  })

  it('supports alternative navigation shortcuts', () => {
    expect(
      shortcut('ArrowRight', {
        altKey: true,
        shiftKey: true,
      }),
    ).toBe('next-tab')

    expect(
      shortcut('ArrowLeft', {
        altKey: true,
        shiftKey: true,
      }),
    ).toBe('previous-tab')
  })

  it('removes the old Alt PageUp and PageDown commands', () => {
    expect(
      shortcut('PageUp', {
        altKey: true,
      }),
    ).toBeNull()

    expect(
      shortcut('PageDown', {
        altKey: true,
      }),
    ).toBeNull()
  })

  it('removes the terminal command and Alt+T shortcut', () => {
    expect(
      shortcut('t', { altKey: true }),
    ).toBeNull()

    expect(
      shortcut('j', { altKey: true }),
    ).toBe('output')

    expect(
      rankPaletteItems(workbenchCommands, 'terminal'),
    ).toEqual([])
  })

  it('identifies disruptive browser shortcuts', () => {
    const browserKeys = [
      'w',
      't',
      'n',
      'r',
      'l',
      'p',
      'o',
      'Tab',
    ]

    for (const key of browserKeys) {
      expect(
        shouldBlockBrowserShortcut({
          key,
          ctrlKey: true,
          metaKey: false,
          altKey: false,
          shiftKey: false,
        }),
      ).toBe(true)
    }
  })

  it('preserves ordinary editing shortcuts', () => {
    const editingKeys = [
      'a',
      'c',
      'v',
      'x',
      'z',
      'y',
      'f',
      'h',
    ]

    for (const key of editingKeys) {
      expect(
        shouldBlockBrowserShortcut({
          key,
          ctrlKey: true,
          metaKey: false,
          altKey: false,
          shiftKey: false,
        }),
      ).toBe(false)
    }
  })
})

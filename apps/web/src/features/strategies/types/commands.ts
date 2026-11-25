
export type WorkbenchAction =
  | 'commands'
  | 'quick-open'
  | 'save'
  | 'search'
  | 'sidebar'
  | 'output'
  | 'focus'
  | 'close-tab'
  | 'next-tab'
  | 'previous-tab'
  | 'projects'
  | 'terminal'

export type PaletteMode = 'commands' | 'files'

export type PaletteItem = {
  id: string
  label: string
  detail?: string
  shortcut?: string
}

export type WorkbenchCommand = PaletteItem & {
  id: WorkbenchAction
}

export const workbenchCommands: WorkbenchCommand[] = [
  {
    id: 'quick-open',
    label: 'File: Quick Open',
    detail: 'Find and open a project file',
    shortcut: 'Alt+P',
  },
  {
    id: 'save',
    label: 'File: Save Workspace',
    detail: 'Save all project files',
    shortcut: 'Ctrl+S',
  },
  {
    id: 'search',
    label: 'Search: Find in Workspace',
    detail: 'Search filenames and source code',
    shortcut: 'Ctrl+Shift+F',
  },
  {
    id: 'sidebar',
    label: 'View: Toggle Sidebar',
    detail: 'Show or hide the Explorer',
    shortcut: 'Alt+B',
  },
  {
    id: 'output',
    label: 'View: Toggle Output',
    detail: 'Show or hide the output console',
    shortcut: 'Alt+J',
  },
  {
    id: 'focus',
    label: 'View: Toggle Focus Mode',
    detail: 'Maximize the editor workspace',
    shortcut: 'Alt+Shift+Z',
  },
  {
    id: 'close-tab',
    label: 'Editor: Close Active Tab',
    detail: 'Close the current editor',
    shortcut: 'Alt+Shift+W',
  },
  {
    id: 'next-tab',
    label: 'Editor: Next Tab',
    detail: 'Switch to the next open file',
    shortcut: 'Alt+PageDown',
  },
  {
    id: 'previous-tab',
    label: 'Editor: Previous Tab',
    detail: 'Switch to the previous open file',
    shortcut: 'Alt+PageUp',
  },
  {
    id: 'projects',
    label: 'Project: Return to Projects',
    detail: 'Save and return to the project manager',
  },
  {
  id: 'terminal',
  label: 'View: Toggle Terminal',
  detail: 'Show or hide the terminal panel',
  shortcut: 'Alt+T',
},
]

export function rankPaletteItems(
  items: PaletteItem[],
  rawQuery: string,
): PaletteItem[] {
  const query = rawQuery.trim().toLowerCase()

  if (!query) {
    return [...items]
  }

  const tokens = query.split(/\s+/)

  return items
    .map((item, index) => {
      const label = item.label.toLowerCase()
      const detail = (item.detail ?? '').toLowerCase()
      const shortcut = (item.shortcut ?? '').toLowerCase()

      const searchable = `${label} ${detail} ${shortcut}`

      if (
        !tokens.every(
          (token) => searchable.includes(token),
        )
      ) {
        return {
          item,
          index,
          score: -1,
        }
      }

      let score = 0

      if (label === query) {
        score += 100
      } else if (label.startsWith(query)) {
        score += 60
      } else if (label.includes(query)) {
        score += 30
      }

      for (const token of tokens) {
        if (label.includes(token)) {
          score += 15
        }

        if (detail.includes(token)) {
          score += 5
        }

        if (shortcut.includes(token)) {
          score += 3
        }
      }

      return {
        item,
        index,
        score,
      }
    })
    .filter((entry) => entry.score >= 0)
    .sort(
      (a, b) =>
        b.score - a.score ||
        a.index - b.index,
    )
    .map((entry) => entry.item)
}

type ShortcutInput = Pick<
  KeyboardEvent,
  'key' | 'ctrlKey' | 'metaKey' |
  'altKey' | 'shiftKey'
>


export function resolveWorkbenchShortcut(
  event: ShortcutInput,
): WorkbenchAction | null {
  const key = event.key.toLowerCase()
  const primary = event.ctrlKey || event.metaKey

  if (primary && !event.altKey) {
    if (!event.shiftKey && key === 's') {
      return 'save'
    }

    if (event.shiftKey && key === 'p') {
      return 'commands'
    }

    if (event.shiftKey && key === 'f') {
      return 'search'
    }

    return null
  }

  if (event.altKey && !primary) {
    // Support both the primary and fallback
    // editor navigation shortcuts.

    if (key === 'arrowright') {
      return 'next-tab'
    }

    if (key === 'arrowleft') {
      return 'previous-tab'
    }

    if (event.shiftKey) {
      switch (key) {
        case 'p':
          return 'commands'

        case 'f':
          return 'search'

        case 'z':
          return 'focus'

        case 'w':
          return 'close-tab'

        default:
          return null
      }
    }

    switch (key) {
      case 'p':
        return 'quick-open'

      case 'b':
        return 'sidebar'

      case 'j':
        return 'output'

      case 't':
        return 'terminal'

      default:
        return null
    }
  }

  return null
}


export function getAdjacentTab(
  tabs: string[],
  activeFileId: string | null,
  direction: 'next' | 'previous',
): string | null {
  if (tabs.length === 0) {
    return null
  }

  const index = activeFileId
    ? tabs.indexOf(activeFileId)
    : -1

  if (index === -1) {
    return direction === 'next'
      ? tabs[0]
      : tabs[tabs.length - 1]
  }

  const offset =
    direction === 'next' ? 1 : -1

  const nextIndex =
    (index + offset + tabs.length) %
    tabs.length

  return tabs[nextIndex]
}

export function shouldBlockBrowserShortcut(
  event: ShortcutInput,
): boolean {
  const key = event.key.toLowerCase()
  const primary = event.ctrlKey || event.metaKey

  // Refresh and browser address-bar navigation.

  if (key === 'f5' || key === 'f6') {
    return true
  }

  // Browser history and home navigation.

  if (event.altKey && !primary) {
    return [
      'arrowleft',
      'arrowright',
      'home',
    ].includes(key)
  }

  if (!primary || event.altKey) {
    return false
  }

  // Potentially disruptive browser shortcuts.
  // Only effective if the browser delivers the event.

  const browserKeys = [
    'w',        // Close tab/window
    't',        // New/reopen tab
    'n',        // New window
    'r',        // Reload page
    'l',        // Address bar
    'p',        // Print
    'o',        // Open local file
    'd',        // Bookmark
    'tab',      // Switch browser tab
    'pageup',
    'pagedown',
  ]

  if (browserKeys.includes(key)) {
    return true
  }

  // Preserve Monaco's Ctrl+H replace command
  // and developer tools shortcuts.

  if (!event.shiftKey && key === 'j') {
    return true
  }

  return false
}

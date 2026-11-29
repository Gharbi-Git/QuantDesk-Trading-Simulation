
export type WorkbenchAction =
  | 'commands'
  | 'quick-open'
  | 'save'
  | 'search'
  | 'show-libraries'
  | 'sidebar'
  | 'output'
  | 'show-output'
  | 'show-problems'
  | 'show-results'
  | 'show-runs'
  | 'run-file'
  | 'run-project'
  | 'edit-run-configurations'
  | 'stop-execution'
  | 'focus'
  | 'close-tab'
  | 'next-tab'
  | 'previous-tab'
  | 'projects'
  | 'go-to-line'
  | 'reveal-file'
  | 'toggle-pin'
  | 'reopen-tab'
  | 'close-right'
  | 'split-right'
  | 'split-down'
  | 'focus-other-group'
  | 'move-other-group'
  | 'close-group'

export type PaletteMode =
  | 'commands'
  | 'files'

export type PaletteItem = {
  id: string
  label: string
  detail?: string
  shortcut?: string
}

export type WorkbenchCommand =
  PaletteItem & {
    id: WorkbenchAction
  }

export const workbenchCommands:
  WorkbenchCommand[] = [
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
      id: 'show-libraries',
      label: 'View: Show Library Manager',
      detail: 'Inspect requested Python dependencies and environment availability',
    },
    {
      id: 'go-to-line',
      label: 'Editor: Go to Line',
      detail: 'Jump to a line and column',
      shortcut: 'Alt+G',
    },
    {
      id: 'reveal-file',
      label: 'File: Reveal in Explorer',
      detail: 'Expand folders and highlight the active file',
      shortcut: 'Alt+Shift+E',
    },
    {
      id: 'toggle-pin',
      label: 'Editor: Toggle Pin',
      detail: 'Pin or unpin the active editor tab',
    },
    {
      id: 'reopen-tab',
      label: 'Editor: Reopen Closed Tab',
      detail: 'Reopen the most recently closed file',
      shortcut: 'Alt+Shift+R',
    },
    {
      id: 'close-right',
      label: 'Editor: Close Tabs to the Right',
      detail: 'Close subsequent unpinned tabs',
    },
    {
      id: 'sidebar',
      label: 'View: Toggle Sidebar',
      detail: 'Show or hide the sidebar',
      shortcut: 'Alt+B',
    },
    {
      id: 'output',
      label: 'View: Toggle Output',
      detail: 'Show or hide the bottom panel',
      shortcut: 'Alt+J',
    },
    {
      id: 'show-output',
      label: 'View: Show Output',
      detail: 'Open program output',
    },
    {
      id: 'show-problems',
      label: 'View: Show Problems',
      detail: 'Open execution diagnostics',
    },
    {
      id: 'show-results',
      label: 'View: Show Results',
      detail: 'Open structured research results',
    },
    {
      id: 'show-runs',
      label: 'View: Show Runs',
      detail: 'Open execution history',
    },
    {
      id: 'run-file',
      label: 'Execution: Run File',
      detail: 'Target the active Python file (runtime unavailable)',
    },
    {
      id: 'run-project',
      label: 'Execution: Run Configuration',
      detail: 'Target the selected named configuration (runtime unavailable)',
    },
    {
      id: 'edit-run-configurations',
      label: 'Execution: Edit Run Configurations',
      detail: 'Create and manage named Python execution configurations',
    },
    {
      id: 'stop-execution',
      label: 'Execution: Stop',
      detail: 'No active execution while runtime is unavailable',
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
      shortcut: 'Alt+Right',
    },
    {
      id: 'previous-tab',
      label: 'Editor: Previous Tab',
      detail: 'Switch to the previous open file',
      shortcut: 'Alt+Left',
    },
    {
      id: 'projects',
      label: 'Project: Return to Projects',
      detail: 'Save and return to the project manager',
    },

{
  id: 'split-right',
  label: 'View: Split Editor Right',
  detail: 'Open another editor group beside the current group',
},
{
  id: 'split-down',
  label: 'View: Split Editor Down',
  detail: 'Open another editor group below the current group',
},
{
  id: 'focus-other-group',
  label: 'View: Focus Other Editor Group',
  detail: 'Activate the other editor group',
},
{
  id: 'move-other-group',
  label: 'Editor: Move to Other Group',
  detail: 'Move the active file to the other editor group',
},
{
  id: 'close-group',
  label: 'View: Close Editor Group',
  detail: 'Merge the current group into the remaining group',
},

  ]

export function rankPaletteItems(
  items: PaletteItem[],
  rawQuery: string,
): PaletteItem[] {
  const query =
    rawQuery.trim().toLowerCase()

  if (!query) {
    return [...items]
  }

  const tokens = query.split(/\s+/)

  return items
    .map((item, index) => {
      const label =
        item.label.toLowerCase()

      const detail =
        (item.detail ?? '').toLowerCase()

      const shortcut =
        (item.shortcut ?? '').toLowerCase()

      const searchable =
        `${label} ${detail} ${shortcut}`

      if (
        !tokens.every(
          (token) =>
            searchable.includes(token),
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
    .filter(
      (entry) => entry.score >= 0,
    )
    .sort(
      (a, b) =>
        b.score - a.score ||
        a.index - b.index,
    )
    .map((entry) => entry.item)
}

type ShortcutInput = Pick<
  KeyboardEvent,
  'key' |
  'ctrlKey' |
  'metaKey' |
  'altKey' |
  'shiftKey'
>

export function resolveWorkbenchShortcut(
  event: ShortcutInput,
): WorkbenchAction | null {
  const key = event.key.toLowerCase()

  const primary =
    event.ctrlKey || event.metaKey

  if (primary && !event.altKey) {
    if (!event.shiftKey && key === 's') {
      return 'save'
    }

    if (!event.shiftKey && key === 'g') {
      return 'go-to-line'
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

        case 'e':
          return 'reveal-file'

        case 'r':
          return 'reopen-tab'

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

      case 'g':
        return 'go-to-line'

      default:
        return null
    }
  }

  return null
}

export function shouldBlockBrowserShortcut(
  event: ShortcutInput,
): boolean {
  const key = event.key.toLowerCase()

  const primary =
    event.ctrlKey || event.metaKey

  if (key === 'f5' || key === 'f6') {
    return true
  }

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

  const browserKeys = [
    'w',
    't',
    'n',
    'r',
    'l',
    'p',
    'o',
    'd',
    'tab',
    'pageup',
    'pagedown',
  ]

  if (browserKeys.includes(key)) {
    return true
  }

  if (!event.shiftKey && key === 'j') {
    return true
  }

  return false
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

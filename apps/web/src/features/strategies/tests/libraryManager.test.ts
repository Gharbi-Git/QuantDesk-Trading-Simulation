import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  inspectDependencyManifest,
  normalizeWorkbenchActivity,
  unavailableEnvironment,
} from '../types/libraryManager'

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

import {
  getShortcutLabel,
  normalizeShortcutOverrides,
  resolveConfiguredShortcut,
} from '../types/shortcutPreferences'

import type {
  WorkspaceNode,
} from '../types/workspace'

function manifest(
  content: string,
): WorkspaceNode {
  return {
    id: 'req',
    parentId: null,
    name: 'requirements.txt',
    kind: 'file',
    content,
  }
}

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

describe('Research Library Manager', () => {

  it('requires a root requirements.txt file and distinguishes folders', () => {
    expect(
      inspectDependencyManifest([]),
    ).toEqual({
      kind: 'missing',
    })

    expect(
      inspectDependencyManifest([
        {
          ...manifest('numpy'),
          parentId: 'folder',
        },
      ]),
    ).toEqual({
      kind: 'missing',
    })

    expect(
      inspectDependencyManifest([
        {
          id: 'req',
          parentId: null,
          name: 'requirements.txt',
          kind: 'folder',
        },
      ]),
    ).toEqual({
      kind: 'not-file',
    })
  })

  it('preserves declarations and line numbers while skipping blank lines and comments', () => {
    expect(
      inspectDependencyManifest([
        manifest(
          '# scientific\r\n numpy==2.0 \r\n\r\npandas>=2; python_version >= "3.12"\r\n# end',
        ),
      ]),
    ).toEqual({
      kind: 'file',
      fileId: 'req',
      declarations: [
        {
          line: 2,
          text: 'numpy==2.0',
        },
        {
          line: 4,
          text: 'pandas>=2; python_version >= "3.12"',
        },
      ],
    })
  })

  it('shows raw directives, extras, inline comments and duplicates without claiming installation', () => {
    expect(
      inspectDependencyManifest([
        manifest(
          '-r other.txt\npackage[extra]>=1 # note\npackage[extra]>=1',
        ),
      ]),
    ).toEqual({
      kind: 'file',
      fileId: 'req',
      declarations: [
        {
          line: 1,
          text: '-r other.txt',
        },
        {
          line: 2,
          text: 'package[extra]>=1 # note',
        },
        {
          line: 3,
          text: 'package[extra]>=1',
        },
      ],
    })
  })

  it('reflects current workspace edits and handles empty manifests', () => {
    expect(
      inspectDependencyManifest([
        manifest(' # comment\n '),
      ]),
    ).toEqual({
      kind: 'file',
      fileId: 'req',
      declarations: [],
    })

    expect(
      inspectDependencyManifest([
        manifest('scipy'),
      ]),
    ).toEqual({
      kind: 'file',
      fileId: 'req',
      declarations: [
        {
          line: 1,
          text: 'scipy',
        },
      ],
    })

    expect(
      unavailableEnvironment.status,
    ).toBe('unavailable')
  })

  it('normalizes old and unknown sidebar selections safely', () => {
    for (const activity of [
      'explorer',
      'search',
      'libraries',
    ]) {
      expect(
        normalizeWorkbenchActivity(activity),
      ).toBe(activity)

      expect(
        normalizeSession(
          { activity },
          [],
        ).activity,
      ).toBe(activity)
    }

    for (const value of [
      undefined,
      null,
      'terminal',
      'unknown',
      1,
    ]) {
      expect(
        normalizeSession(
          { activity: value },
          [],
        ).activity,
      ).toBe('explorer')
    }

    expect(
      defaultSession([]).activity,
    ).toBe('explorer')
  })

  it('persists Library Manager per owner and project', () => {
    const storage = memoryStorage()

    const session = {
      ...defaultSession([]),
      activity: 'libraries' as const,
      sidebarVisible: false,
      activeBottomPanel: 'results' as const,
    }

    expect(
      saveSession(
        storage,
        'a',
        'p',
        session,
      ),
    ).toBe(true)

    expect(
      loadSession(
        storage,
        'a',
        'p',
        [],
      ),
    ).toEqual(session)

    expect(
      loadSession(
        storage,
        'b',
        'p',
        [],
      ).activity,
    ).toBe('explorer')

    expect(
      loadSession(
        storage,
        'a',
        'q',
        [],
      ).activity,
    ).toBe('explorer')
  })

  it('registers the command and an opt-in shortcut without changing existing defaults', () => {
    expect(
      rankPaletteItems(
        workbenchCommands,
        'library manager',
      )[0]?.id,
    ).toBe('show-libraries')

    expect(
      getShortcutLabel(
        'show-libraries',
        {},
      ),
    ).toBe('Unassigned')

    const overrides =
      normalizeShortcutOverrides({
        'show-libraries': 'Alt+Shift+U',
        save: 'Alt+Shift+S',
      })

    expect(overrides).toEqual({
      'show-libraries': 'Alt+Shift+U',
      save: 'Alt+Shift+S',
    })

    expect(
      resolveConfiguredShortcut(
        {
          key: 'u',
          altKey: true,
          shiftKey: true,
          ctrlKey: false,
          metaKey: false,
        } as KeyboardEvent,
        overrides,
      ),
    ).toBe('show-libraries')
  })
})

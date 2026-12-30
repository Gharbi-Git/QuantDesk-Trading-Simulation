import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  activeServerProjectKey,
  createLocalResearchTarget,
  createServerResearchReference,
  createServerResearchTarget,
  rememberResearchSelection,
  rememberResearchTarget,
  researchSelectionKey,
  researchTargetKey,
  resolveResearchSelection,
  restoreResearchSelection,
  restoreServerResearchReference,
} from '../types/researchProjectTarget'

import {
  activeProjectKey,
  rememberActiveProject,
} from '../types/session'

import {
  saveProjects,
} from '../types/projects'

import type {
  ResearchProject,
} from '../types/projects'

import type {
  ResearchProjectResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Test fixtures
// ============================================================

const OWNER = 'player-1'

const OTHER_OWNER = 'player-2'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const localProject: ResearchProject = {
  id: 'momentum',
  name: 'momentum-research',
  template: 'momentum',
}

const serverProject: ResearchProjectResponse = {
  id: PROJECT_ID,
  name: 'Server research',
  template: 'modular',
  blueprintVersion: '1.0',

  currentRevisionId: OTHER_PROJECT_ID,
  currentRevisionNumber: 1,
  version: 1,

  createdAtUtc: '2026-12-02T10:00:00Z',
  updatedAtUtc: '2026-12-02T10:00:00Z',
}

function memoryStorage() {
  const data = new Map<string, string>()

  return {
    getItem(key: string): string | null {
      return data.get(key) ?? null
    },

    setItem(key: string, value: string): void {
      data.set(key, value)
    },

    removeItem(key: string): void {
      data.delete(key)
    },
  }
}

function setup() {
  return {
    storage: memoryStorage(),
    tabStorage: memoryStorage(),
  }
}

// ============================================================
// 2. Server session restoration
// ============================================================

describe('Server research session restoration', () => {
  it('remembers the active server project ID', () => {
    const { tabStorage } = setup()

    const reference =
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      )

    expect(
      rememberResearchSelection(
        tabStorage,
        OWNER,
        reference,
      ),
    ).toBe(true)

    expect(
      tabStorage.getItem(
        activeServerProjectKey(OWNER),
      ),
    ).toBe(PROJECT_ID)
  })

  it('restores the active server project after refresh', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    const reference =
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      )

    rememberResearchSelection(
      tabStorage,
      OWNER,
      reference,
    )

    expect(
      restoreResearchSelection(
        storage,
        tabStorage,
        OWNER,
      ),
    ).toEqual(reference)
  })

  it('does not require a local project catalog', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    saveProjects(
      storage,
      OWNER,
      [],
    )

    rememberResearchSelection(
      tabStorage,
      OWNER,
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      ),
    )

    expect(
      restoreResearchSelection(
        storage,
        tabStorage,
        OWNER,
      ),
    ).toEqual({
      storage: 'server',
      ownerId: OWNER,
      projectId: PROJECT_ID,
    })
  })

  it('does not save metadata or source in the active reference', () => {
    const { tabStorage } = setup()

    rememberResearchTarget(
      tabStorage,
      OWNER,
      createServerResearchTarget(
        OWNER,
        serverProject,
      ),
    )

    expect(
      tabStorage.getItem(
        activeServerProjectKey(OWNER),
      ),
    ).toBe(PROJECT_ID)
  })

  it('restores no project without an active session', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    expect(
      restoreResearchSelection(
        storage,
        tabStorage,
        OWNER,
      ),
    ).toBeNull()
  })

  it('remembers the most recently selected server project', () => {
    const { tabStorage } = setup()

    rememberResearchSelection(
      tabStorage,
      OWNER,
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      ),
    )

    rememberResearchSelection(
      tabStorage,
      OWNER,
      createServerResearchReference(
        OWNER,
        OTHER_PROJECT_ID,
      ),
    )

    expect(
      restoreServerResearchReference(
        tabStorage,
        OWNER,
      )?.projectId,
    ).toBe(OTHER_PROJECT_ID)
  })
})

// ============================================================
// 3. Local and server session separation
// ============================================================

describe('Research session storage separation', () => {
  it('clears the local active session when opening a server project', () => {
    const { tabStorage } = setup()

    rememberActiveProject(
      tabStorage,
      OWNER,
      localProject.id,
    )

    rememberResearchSelection(
      tabStorage,
      OWNER,
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      ),
    )

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER),
      ),
    ).toBeNull()
  })

  it('clears the server session when opening a local project', () => {
    const { tabStorage } = setup()

    rememberResearchSelection(
      tabStorage,
      OWNER,
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      ),
    )

    rememberResearchSelection(
      tabStorage,
      OWNER,
      createLocalResearchTarget(
        OWNER,
        localProject,
      ),
    )

    expect(
      tabStorage.getItem(
        activeServerProjectKey(OWNER),
      ),
    ).toBeNull()

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER),
      ),
    ).toBe(localProject.id)
  })

  it('preserves legacy local workspace restoration', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    rememberActiveProject(
      tabStorage,
      OWNER,
      'momentum',
    )

    const restored =
      restoreResearchSelection(
        storage,
        tabStorage,
        OWNER,
      )

    expect(restored?.storage)
      .toBe('local')
  })

  it('clears both project references when returning to Projects', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    rememberActiveProject(
      tabStorage,
      OWNER,
      localProject.id,
    )

    tabStorage.setItem(
      activeServerProjectKey(OWNER),
      PROJECT_ID,
    )

    rememberResearchSelection(
      tabStorage,
      OWNER,
      null,
    )

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER),
      ),
    ).toBeNull()

    expect(
      tabStorage.getItem(
        activeServerProjectKey(OWNER),
      ),
    ).toBeNull()

    expect(
      restoreResearchSelection(
        storage,
        tabStorage,
        OWNER,
      ),
    ).toBeNull()
  })

  it('prefers the explicit server reference if both keys exist', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    rememberActiveProject(
      tabStorage,
      OWNER,
      'momentum',
    )

    tabStorage.setItem(
      activeServerProjectKey(OWNER),
      PROJECT_ID,
    )

    expect(
      restoreResearchSelection(
        storage,
        tabStorage,
        OWNER,
      )?.storage,
    ).toBe('server')
  })
})

// ============================================================
// 4. Account and tab isolation
// ============================================================

describe('Research session isolation', () => {
  it('does not restore another account server project', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    rememberResearchSelection(
      tabStorage,
      OWNER,
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      ),
    )

    expect(
      restoreResearchSelection(
        storage,
        tabStorage,
        OTHER_OWNER,
      ),
    ).toBeNull()
  })

  it('rejects selection belonging to another account', () => {
    const { tabStorage } = setup()

    const selection =
      createServerResearchReference(
        OTHER_OWNER,
        PROJECT_ID,
      )

    expect(
      rememberResearchSelection(
        tabStorage,
        OWNER,
        selection,
      ),
    ).toBe(false)

    expect(
      resolveResearchSelection(
        OWNER,
        selection,
      ),
    ).toBeNull()
  })

  it('does not clear another account reference', () => {
    const { tabStorage } = setup()

    rememberResearchSelection(
      tabStorage,
      OTHER_OWNER,
      createServerResearchReference(
        OTHER_OWNER,
        OTHER_PROJECT_ID,
      ),
    )

    rememberResearchSelection(
      tabStorage,
      OWNER,
      null,
    )

    expect(
      tabStorage.getItem(
        activeServerProjectKey(OTHER_OWNER),
      ),
    ).toBe(OTHER_PROJECT_ID)
  })

  it('keeps independent tab storage isolated', () => {
    const firstTab = memoryStorage()

    const secondTab = memoryStorage()

    rememberResearchSelection(
      firstTab,
      OWNER,
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      ),
    )

    expect(
      restoreServerResearchReference(
        secondTab,
        OWNER,
      ),
    ).toBeNull()
  })

  it('rejects restoration without an authenticated owner', () => {
    expect(
      resolveResearchSelection(
        null,
        createServerResearchReference(
          OWNER,
          PROJECT_ID,
        ),
      ),
    ).toBeNull()
  })
})

// ============================================================
// 5. Invalid session references
// ============================================================

describe('Server research session validation', () => {
  it.each([
    '',
    'momentum',
    'not-a-guid',
    '{"id":"invalid"}',
    '00000000-0000-0000-0000-000000000000',
  ])(
    'rejects invalid stored server ID %s',
    (id) => {
      const { tabStorage } = setup()

      tabStorage.setItem(
        activeServerProjectKey(OWNER),
        id,
      )

      expect(
        restoreServerResearchReference(
          tabStorage,
          OWNER,
        ),
      ).toBeNull()
    },
  )

  it('rejects construction with an invalid server ID', () => {
    expect(() =>
      createServerResearchReference(
        OWNER,
        'invalid',
      ),
    ).toThrow()
  })

  it('falls back to local restoration if the server reference is invalid', () => {
    const {
      storage,
      tabStorage,
    } = setup()

    rememberActiveProject(
      tabStorage,
      OWNER,
      'momentum',
    )

    tabStorage.setItem(
      activeServerProjectKey(OWNER),
      'invalid',
    )

    expect(
      restoreResearchSelection(
        storage,
        tabStorage,
        OWNER,
      )?.storage,
    ).toBe('local')
  })
})

// ============================================================
// 6. Stable workbench identity
// ============================================================

describe('Restored research workbench identity', () => {
  it('uses the same identity before and after refresh', () => {
    const original =
      createServerResearchTarget(
        OWNER,
        serverProject,
      )

    const restored =
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      )

    expect(
      researchSelectionKey(restored),
    ).toBe(
      researchTargetKey(original),
    )
  })

  it('separates local and server projects with identical IDs', () => {
    const local =
      createLocalResearchTarget(
        OWNER,
        {
          ...localProject,
          id: PROJECT_ID,
        },
      )

    const server =
      createServerResearchReference(
        OWNER,
        PROJECT_ID,
      )

    expect(
      researchSelectionKey(local),
    ).not.toBe(
      researchSelectionKey(server),
    )
  })
})
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  createLocalResearchTarget,
  createServerResearchTarget,
  rememberResearchTarget,
  researchTargetKey,
  resolveResearchTarget,
  restoreLocalResearchTarget,
} from '../types/researchProjectTarget'

import {
  activeProjectKey,
  rememberActiveProject,
} from '../types/session'

import {
  saveProjects,
  workspaceKey,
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

const OWNER_ID = 'player-1'

const OTHER_OWNER_ID = 'player-2'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const localProject: ResearchProject = {
  id: PROJECT_ID,
  name: 'Local Quantitative Research',
  template: 'blank',
}

const serverProject: ResearchProjectResponse = {
  id: PROJECT_ID,
  name: 'Server Quantitative Research',
  template: 'modular',

  blueprintVersion: '1.0',

  currentRevisionId: REVISION_ID,
  currentRevisionNumber: 1,
  version: 5,

  createdAtUtc: '2026-12-02T10:00:00Z',
  updatedAtUtc: '2026-12-02T11:00:00Z',
}

function memoryStorage() {
  const data = new Map<string, string>()

  return {
    getItem(key: string): string | null {
      return data.get(key) ?? null
    },

    setItem(
      key: string,
      value: string,
    ): void {
      data.set(key, value)
    },

    removeItem(key: string): void {
      data.delete(key)
    },
  }
}

function setupLocalWorkspace(
  ownerId = OWNER_ID,
) {
  const storage = memoryStorage()

  const tabStorage = memoryStorage()

  saveProjects(
    storage,
    ownerId,
    [localProject],
  )

  storage.setItem(
    workspaceKey(
      ownerId,
      localProject.id,
    ),
    JSON.stringify({
      version: 1,
      nodes: [
        {
          id: 'main-file',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: 'print("QuantDesk")',
        },
      ],
    }),
  )

  return {
    storage,
    tabStorage,
  }
}

// ============================================================
// 2. Explicit storage targets
// ============================================================

describe('Research project target construction', () => {
  it('constructs an explicitly local target', () => {
    expect(
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      ),
    ).toEqual({
      storage: 'local',
      ownerId: OWNER_ID,
      project: localProject,
    })
  })

  it('constructs an explicitly server-backed target', () => {
    expect(
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      ),
    ).toEqual({
      storage: 'server',
      ownerId: OWNER_ID,
      project: serverProject,
    })
  })

  it('preserves backend blueprint information', () => {
    const target =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    expect(target.project.template)
      .toBe('modular')

    expect(target.project.blueprintVersion)
      .toBe('1.0')

    expect(target.project.currentRevisionId)
      .toBe(REVISION_ID)

    expect(target.project.version)
      .toBe(5)
  })

  it('does not infer project storage from a UUID', () => {
    const local =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    const server =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    expect(local.project.id)
      .toBe(server.project.id)

    expect(local.storage)
      .toBe('local')

    expect(server.storage)
      .toBe('server')
  })

  it('preserves the legacy momentum project identity', () => {
    const legacyProject: ResearchProject = {
      id: 'momentum',
      name: 'momentum-research',
      template: 'momentum',
    }

    const target =
      createLocalResearchTarget(
        OWNER_ID,
        legacyProject,
      )

    expect(target.project.id)
      .toBe('momentum')

    expect(target.storage)
      .toBe('local')
  })
})

// ============================================================
// 3. Account isolation
// ============================================================

describe('Research target account isolation', () => {
  it('accepts a local target belonging to the active account', () => {
    const target =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    expect(
      resolveResearchTarget(
        OWNER_ID,
        target,
      ),
    ).toBe(target)
  })

  it('accepts a server target belonging to the active account', () => {
    const target =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    expect(
      resolveResearchTarget(
        OWNER_ID,
        target,
      ),
    ).toBe(target)
  })

  it('rejects a local target belonging to another account', () => {
    const target =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    expect(
      resolveResearchTarget(
        OTHER_OWNER_ID,
        target,
      ),
    ).toBeNull()
  })

  it('rejects a server target belonging to another account', () => {
    const target =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    expect(
      resolveResearchTarget(
        OTHER_OWNER_ID,
        target,
      ),
    ).toBeNull()
  })

  it('rejects project navigation without an active account', () => {
    const target =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    expect(
      resolveResearchTarget(
        null,
        target,
      ),
    ).toBeNull()
  })

  it('supports returning to project management', () => {
    expect(
      resolveResearchTarget(
        OWNER_ID,
        null,
      ),
    ).toBeNull()
  })
})

// ============================================================
// 4. Workbench identity
// ============================================================

describe('Research workbench target identity', () => {
  it('separates local and server projects with identical IDs', () => {
    const local =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    const server =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    expect(
      researchTargetKey(local),
    ).not.toBe(
      researchTargetKey(server),
    )
  })

  it('separates projects belonging to different accounts', () => {
    const first =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    const second =
      createLocalResearchTarget(
        OTHER_OWNER_ID,
        localProject,
      )

    expect(
      researchTargetKey(first),
    ).not.toBe(
      researchTargetKey(second),
    )
  })

  it('separates different projects belonging to one account', () => {
    const first =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    const second =
      createLocalResearchTarget(
        OWNER_ID,
        {
          ...localProject,
          id: 'another-project',
        },
      )

    expect(
      researchTargetKey(first),
    ).not.toBe(
      researchTargetKey(second),
    )
  })

  it('preserves the workbench identity after project renaming', () => {
    const original =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    const renamed =
      createLocalResearchTarget(
        OWNER_ID,
        {
          ...localProject,
          name: 'Renamed Research',
        },
      )

    expect(
      researchTargetKey(original),
    ).toBe(
      researchTargetKey(renamed),
    )
  })

  it('preserves server workbench identity across revisions', () => {
    const original =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    const updated =
      createServerResearchTarget(
        OWNER_ID,
        {
          ...serverProject,
          version: 6,

          currentRevisionNumber: 2,

          currentRevisionId:
            '33333333-3333-4333-8333-333333333333',
        },
      )

    expect(
      researchTargetKey(original),
    ).toBe(
      researchTargetKey(updated),
    )
  })
})

// ============================================================
// 5. Legacy active-project session compatibility
// ============================================================

describe('Research target session compatibility', () => {
  it('preserves the existing local active-project format', () => {
    const tabStorage = memoryStorage()

    const target =
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      )

    expect(
      rememberResearchTarget(
        tabStorage,
        OWNER_ID,
        target,
      ),
    ).toBe(true)

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER_ID),
      ),
    ).toBe(PROJECT_ID)
  })

  it('restores an existing local project as a local target', () => {
    const {
      storage,
      tabStorage,
    } = setupLocalWorkspace()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      localProject.id,
    )

    expect(
      restoreLocalResearchTarget(
        storage,
        tabStorage,
        OWNER_ID,
      ),
    ).toEqual(
      createLocalResearchTarget(
        OWNER_ID,
        localProject,
      ),
    )
  })

  it('returns no target when there is no active local session', () => {
    const {
      storage,
      tabStorage,
    } = setupLocalWorkspace()

    expect(
      restoreLocalResearchTarget(
        storage,
        tabStorage,
        OWNER_ID,
      ),
    ).toBeNull()
  })

  it('restores the original momentum workspace', () => {
    const storage = memoryStorage()

    const tabStorage = memoryStorage()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      'momentum',
    )

    const target =
      restoreLocalResearchTarget(
        storage,
        tabStorage,
        OWNER_ID,
      )

    expect(target?.storage)
      .toBe('local')

    expect(target?.project.id)
      .toBe('momentum')
  })

  it('does not restore a deleted local project', () => {
    const {
      storage,
      tabStorage,
    } = setupLocalWorkspace()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      localProject.id,
    )

    saveProjects(
      storage,
      OWNER_ID,
      [],
    )

    expect(
      restoreLocalResearchTarget(
        storage,
        tabStorage,
        OWNER_ID,
      ),
    ).toBeNull()
  })

  it('does not restore a local project with corrupted source files', () => {
    const {
      storage,
      tabStorage,
    } = setupLocalWorkspace()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      localProject.id,
    )

    storage.setItem(
      workspaceKey(
        OWNER_ID,
        localProject.id,
      ),
      '{invalid-json',
    )

    expect(
      restoreLocalResearchTarget(
        storage,
        tabStorage,
        OWNER_ID,
      ),
    ).toBeNull()
  })
})

// ============================================================
// 6. Server and local session separation
// ============================================================

describe('Research target storage separation', () => {
  it('never stores a server project in the legacy local session', () => {
    const tabStorage = memoryStorage()

    const target =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    expect(
      rememberResearchTarget(
        tabStorage,
        OWNER_ID,
        target,
      ),
    ).toBe(true)

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER_ID),
      ),
    ).toBeNull()
  })

  it('clears the local active session when selecting a server target', () => {
    const {
      storage,
      tabStorage,
    } = setupLocalWorkspace()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      PROJECT_ID,
    )

    const target =
      createServerResearchTarget(
        OWNER_ID,
        serverProject,
      )

    rememberResearchTarget(
      tabStorage,
      OWNER_ID,
      target,
    )

    expect(
      restoreLocalResearchTarget(
        storage,
        tabStorage,
        OWNER_ID,
      ),
    ).toBeNull()

    // Local source files remain untouched.
    expect(
      storage.getItem(
        workspaceKey(
          OWNER_ID,
          PROJECT_ID,
        ),
      ),
    ).not.toBeNull()
  })

  it('clears the active session when returning to project management', () => {
    const tabStorage = memoryStorage()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      PROJECT_ID,
    )

    expect(
      rememberResearchTarget(
        tabStorage,
        OWNER_ID,
        null,
      ),
    ).toBe(true)

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER_ID),
      ),
    ).toBeNull()
  })

  it('rejects persistence of another account local target', () => {
    const tabStorage = memoryStorage()

    const target =
      createLocalResearchTarget(
        OTHER_OWNER_ID,
        localProject,
      )

    expect(
      rememberResearchTarget(
        tabStorage,
        OWNER_ID,
        target,
      ),
    ).toBe(false)

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER_ID),
      ),
    ).toBeNull()
  })

  it('rejects persistence of another account server target', () => {
    const tabStorage = memoryStorage()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      PROJECT_ID,
    )

    const target =
      createServerResearchTarget(
        OTHER_OWNER_ID,
        serverProject,
      )

    expect(
      rememberResearchTarget(
        tabStorage,
        OWNER_ID,
        target,
      ),
    ).toBe(false)

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER_ID),
      ),
    ).toBe(PROJECT_ID)
  })

  it('does not clear another account active project session', () => {
    const tabStorage = memoryStorage()

    rememberActiveProject(
      tabStorage,
      OWNER_ID,
      PROJECT_ID,
    )

    rememberActiveProject(
      tabStorage,
      OTHER_OWNER_ID,
      'other-project',
    )

    rememberResearchTarget(
      tabStorage,
      OWNER_ID,
      null,
    )

    expect(
      tabStorage.getItem(
        activeProjectKey(OWNER_ID),
      ),
    ).toBeNull()

    expect(
      tabStorage.getItem(
        activeProjectKey(OTHER_OWNER_ID),
      ),
    ).toBe('other-project')
  })
})
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  configuredExecutionBlockReason,
} from '../types/serverExecutionAvailability'

import type {
  ServerRunConfigurationState,
} from '../hooks/useServerRunConfigurations'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import type {
  WorkspaceNode,
} from '../types/workspace'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const CONFIGURATION_ID =
  '33333333-3333-4333-8333-333333333333'

const NEXT_REVISION_ID =
  '44444444-4444-4444-8444-444444444444'

const NOW = '2026-12-03T12:00:00Z'

function workspace(): ServerWorkspaceState {
  const nodes: WorkspaceNode[] = [
    {
      id: 'main',
      parentId: null,
      name: 'main.py',
      kind: 'file',
      content: 'lookback = 252',
    },
  ]

  return {
    projectId: PROJECT_ID,
    status: 'ready',

    baseline: {
      project: {
        id: PROJECT_ID,
        name: 'Execution research',
        template: 'blank',
        blueprintVersion: '1.0',
        currentRevisionId: REVISION_ID,
        currentRevisionNumber: 5,
        version: 5,
        createdAtUtc: NOW,
        updatedAtUtc: NOW,
      },

      revision: {
        id: REVISION_ID,
        projectId: PROJECT_ID,
        revisionNumber: 5,
        formatVersion: '1.0',
        archiveDigest:
          `sha256:${'a'.repeat(64)}`,
        compressedSizeBytes: 1024,
        uncompressedSizeBytes: 4096,
        entryCount: 2,
        createdAtUtc: NOW,
      },

      nodes: structuredClone(nodes),
    },

    nodes,
    dirty: false,
    error: null,
    requiresReload: false,
  }
}

function configurations():
  ServerRunConfigurationState {
  return {
    status: 'ready',

    activeConfigurationId: CONFIGURATION_ID,

    error: null,
    requiresRefresh: false,

    catalog: {
      projectId: PROJECT_ID,
      currentRevisionId: REVISION_ID,
      currentRevisionNumber: 5,

      items: [
        {
          configuration: {
            id: CONFIGURATION_ID,
            projectId: PROJECT_ID,
            name: 'Volatility research',
            entryPointFileId: 'main',
            mode: 'research',
            environmentProfileId: null,
            resourceProfileId: null,

            parameters: {
              lookback: 252,
            },

            version: 2,
            createdAtUtc: NOW,
            updatedAtUtc: NOW,
          },

          entryPoint: {
            status: 'available',
            path: 'main.py',
            isAvailable: true,
          },

          workspaceRevisionId: REVISION_ID,
        },
      ],
    },
  }
}

describe('Configured server execution availability', () => {
  it('accepts a consistent committed execution target', () => {
    expect(
      configuredExecutionBlockReason(
        configurations(),
        workspace(),
      ),
    ).toBeNull()
  })

  it('rejects a workspace that has not loaded', () => {
    expect(
      configuredExecutionBlockReason(
        configurations(),
        {
          ...workspace(),
          baseline: null,
          status: 'loading',
        },
      ),
    ).toContain('workspace must be ready')
  })

  it('rejects a pending workspace save', () => {
    expect(
      configuredExecutionBlockReason(
        configurations(),
        {
          ...workspace(),
          status: 'saving',
        },
      ),
    ).toContain('workspace must be ready')
  })

  it('rejects unresolved workspace conflicts', () => {
    expect(
      configuredExecutionBlockReason(
        configurations(),
        {
          ...workspace(),
          requiresReload: true,
        },
      ),
    ).toContain('workspace must be ready')
  })

  it('rejects unsaved workspace changes', () => {
    expect(
      configuredExecutionBlockReason(
        configurations(),
        {
          ...workspace(),
          dirty: true,
        },
      ),
    ).toContain('Save your workspace changes')
  })

  it('rejects an unavailable configuration catalog', () => {
    expect(
      configuredExecutionBlockReason(
        {
          ...configurations(),
          catalog: null,
        },
        workspace(),
      ),
    ).toContain('Refresh the run configuration')
  })

  it('rejects a catalog requiring refresh', () => {
    expect(
      configuredExecutionBlockReason(
        {
          ...configurations(),
          requiresRefresh: true,
        },
        workspace(),
      ),
    ).toContain('Refresh the run configuration')
  })

  it('rejects pending configuration mutations', () => {
    expect(
      configuredExecutionBlockReason(
        {
          ...configurations(),
          status: 'mutating',
        },
        workspace(),
      ),
    ).toContain('Refresh the run configuration')
  })

  it('rejects configurations resolved against another revision', () => {
    const state = configurations()

    const mismatched = {
      ...state,

      catalog: {
        ...state.catalog!,
        currentRevisionId: NEXT_REVISION_ID,
        currentRevisionNumber: 6,
      },
    }

    expect(
      configuredExecutionBlockReason(
        mismatched,
        workspace(),
      ),
    ).toContain('different workspace revision')
  })

  it('rejects a catalog belonging to another project', () => {
    const state = configurations()

    expect(
      configuredExecutionBlockReason(
        {
          ...state,

          catalog: {
            ...state.catalog!,
            projectId: NEXT_REVISION_ID,
          },
        },
        workspace(),
      ),
    ).toContain('different workspace revision')
  })

  it('requires an explicitly selected configuration', () => {
    expect(
      configuredExecutionBlockReason(
        {
          ...configurations(),
          activeConfigurationId: null,
        },
        workspace(),
      ),
    ).toContain('Select a persisted run configuration')
  })

  it('rejects a deleted configuration selection', () => {
    const state = configurations()

    expect(
      configuredExecutionBlockReason(
        {
          ...state,

          catalog: {
            ...state.catalog!,
            items: [],
          },
        },
        workspace(),
      ),
    ).toContain('no longer exists')
  })

  it('rejects a configuration with a missing entry point', () => {
    const state = configurations()

    state.catalog!.items[0].entryPoint = {
      status: 'missing',
      path: null,
      isAvailable: false,
    }

    expect(
      configuredExecutionBlockReason(
        state,
        workspace(),
      ),
    ).toContain('Python entry point missing or invalid')
  })

  it('rejects an inconsistent available entry point', () => {
    const current = workspace()

    const invalid = {
      ...current,

      baseline: {
        ...current.baseline!,
        nodes: [],
      },

      nodes: [],
    }

    expect(
      configuredExecutionBlockReason(
        configurations(),
        invalid,
      ),
    ).toContain('not present in the committed workspace')
  })

  it('does not accept a newly created unsaved entry point', () => {
    const current = workspace()

    const invalid = {
      ...current,

      baseline: {
        ...current.baseline!,
        nodes: [],
      },

      dirty: true,
    }

    expect(
      configuredExecutionBlockReason(
        configurations(),
        invalid,
      ),
    ).not.toBeNull()
  })
})
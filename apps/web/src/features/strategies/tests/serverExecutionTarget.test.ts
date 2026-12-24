
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  resolveServerExecutionTarget,
} from '../types/serverExecutionTarget'

import type {
  CommittedExecutionTarget,
  ExecutionTargetBlockCode,
  ResolveExecutionTargetInput,
} from '../types/serverExecutionTarget'

import type {
  ServerWorkspaceState,
} from '../hooks/useServerResearchWorkspace'

import type {
  ServerRunConfigurationState,
} from '../hooks/useServerRunConfigurations'

import type {
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Test identities
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const CONFIGURATION_ID =
  '33333333-3333-4333-8333-333333333333'

const OTHER_ID =
  '44444444-4444-4444-8444-444444444444'

const NOW =
  '2026-12-14T12:00:00Z'

const DIGEST =
  `sha256:${'a'.repeat(64)}`

// ============================================================
// 2. Workspace fixtures
// ============================================================

function createWorkspace():
  ServerWorkspaceState {
  const nodes: WorkspaceNode[] = [
    {
      id: 'main',
      parentId: null,
      name: 'main.py',
      kind: 'file',
      content: 'print("QuantDesk")',
    },

    {
      id: 'src',
      parentId: null,
      name: 'src',
      kind: 'folder',
    },

    {
      id: 'pricing',
      parentId: 'src',
      name: 'pricing.PY',
      kind: 'file',
      content: 'price = 100',
    },

    {
      id: 'readme',
      parentId: null,
      name: 'README.md',
      kind: 'file',
      content: '# Research',
    },
  ]

  return {
    projectId: PROJECT_ID,

    status: 'ready',

    baseline: {
      project: {
        id: PROJECT_ID,

        name: 'QuantDesk pricing research',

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

        archiveDigest: DIGEST,

        compressedSizeBytes: 1024,

        uncompressedSizeBytes: 4096,

        entryCount: 5,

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

// ============================================================
// 3. Persisted run configuration fixtures
// ============================================================

function createConfigurations():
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

            name: 'Pricing script',

            entryPointFileId: 'pricing',

            mode: 'script',

            environmentProfileId: null,

            resourceProfileId: null,

            parameters: {},

            version: 2,

            createdAtUtc: NOW,

            updatedAtUtc: NOW,
          },

          entryPoint: {
            status: 'available',

            path: 'src/pricing.PY',

            isAvailable: true,
          },

          workspaceRevisionId: REVISION_ID,
        },
      ],
    },
  }
}

function directInput():
  ResolveExecutionTargetInput {
  return {
    storage: 'server',

    projectId: PROJECT_ID,

    action: {
      kind: 'run-file',

      fileId: 'main',
    },

    workspace: createWorkspace(),
  }
}

function configuredInput():
  ResolveExecutionTargetInput {
  return {
    ...directInput(),

    action: {
      kind: 'run-project',
    },

    configurations:
      createConfigurations(),
  }
}

function requireTarget(
  input: ResolveExecutionTargetInput,
): CommittedExecutionTarget {
  const result =
    resolveServerExecutionTarget(input)

  if (!result.ok) {
    throw new Error(
      `Unexpected block: ${result.code}: ${result.reason}`,
    )
  }

  return result.target
}

function expectBlocked(
  input: ResolveExecutionTargetInput,
  code: ExecutionTargetBlockCode,
): void {
  const result =
    resolveServerExecutionTarget(input)

  expect(result).toMatchObject({
    ok: false,
    code,
  })

  if (result.ok) {
    throw new Error(
      'Expected execution target rejection.',
    )
  }

  expect(result.reason.length)
    .toBeGreaterThan(0)

  expect(result)
    .not.toHaveProperty('target')
}

// ============================================================
// 4. Accepted execution targets
// ============================================================

describe('Committed execution targets', () => {
  it('resolves a committed Python file', () => {
    const target =
      requireTarget(directInput())

    expect(target).toMatchObject({
      kind: 'run-file',

      projectId: PROJECT_ID,

      revisionId: REVISION_ID,

      revisionNumber: 5,

      archiveDigest: DIGEST,

      entryPointFileId: 'main',

      entryPointPath: 'main.py',

      configurationId: null,

      configurationVersion: null,

      configurationName: null,
    })

    expect(target.submission).toEqual({
      contractVersion: '1.0',

      projectId: PROJECT_ID,

      expectedRevision: REVISION_ID,

      entryPointFileId: 'main',

      mode: 'SCRIPT',

      parameters: {},

      datasets: [],
    })
  })

  it('resolves nested Python paths and uppercase extensions', () => {
    const target = requireTarget({
      ...directInput(),

      action: {
        kind: 'run-file',

        fileId: 'pricing',
      },
    })

    expect(target.entryPointPath)
      .toBe('src/pricing.PY')

    expect(
      target.submission.entryPointFileId,
    ).toBe('pricing')
  })

  it('accepts logically identical workspace node ordering', () => {
    const input = directInput()

    const workspace = input.workspace!

    const target = requireTarget({
      ...input,

      workspace: {
        ...workspace,

        nodes: [
          ...workspace.nodes,
        ].reverse(),
      },
    })

    expect(target.revisionId)
      .toBe(REVISION_ID)
  })

  it('accepts case-insensitive server project GUIDs', () => {
    const projectId =
      'abcdefab-abcd-4abc-8abc-abcdefabcdef'

    const input = directInput()

    const workspace = input.workspace!

    const baseline = workspace.baseline!

    const target = requireTarget({
      ...input,

      projectId: projectId.toUpperCase(),

      workspace: {
        ...workspace,

        projectId,

        baseline: {
          ...baseline,

          project: {
            ...baseline.project,

            id: projectId,
          },

          revision: {
            ...baseline.revision!,

            projectId,
          },
        },
      },
    })

    expect(target.projectId)
      .toBe(projectId)
  })

  it('resolves a persisted SCRIPT configuration', () => {
    const target =
      requireTarget(configuredInput())

    expect(target).toMatchObject({
      kind: 'run-project',

      configurationId:
        CONFIGURATION_ID,

      configurationVersion: 2,

      configurationName:
        'Pricing script',

      entryPointFileId: 'pricing',

      entryPointPath:
        'src/pricing.PY',
    })

    expect(target.submission).toEqual({
      contractVersion: '1.0',

      projectId: PROJECT_ID,

      expectedRevision: REVISION_ID,

      entryPointFileId: 'pricing',

      mode: 'SCRIPT',

      parameters: {},

      datasets: [],
    })
  })

  it('preserves explicitly configured execution profiles', () => {
    const input =
      configuredInput()

    const configuration =
      input.configurations!
        .catalog!
        .items[0]
        .configuration

    configuration.environmentProfileId =
      'python-default'

    configuration.resourceProfileId =
      'standard'

    const target = requireTarget(input)

    expect(target.submission).toMatchObject({
      environmentProfileId:
        'python-default',

      resourceProfileId:
        'standard',
    })
  })

  it('leaves environment approval to the backend', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .configuration
      .environmentProfileId =
        'custom-approved-profile'

    const target =
      requireTarget(input)

    expect(
      target.submission.environmentProfileId,
    ).toBe(
      'custom-approved-profile',
    )
  })

  it('does not apply an unrelated configuration to direct execution', () => {
    const configurations =
      createConfigurations()

    configurations.catalog!
      .items[0]
      .configuration
      .mode = 'backtest'

    const target = requireTarget({
      ...directInput(),

      configurations,
    })

    expect(target.kind)
      .toBe('run-file')

    expect(target.configurationId)
      .toBeNull()

    expect(target.submission.mode)
      .toBe('SCRIPT')

    expect(target.entryPointFileId)
      .toBe('main')
  })

  it('returns detached execution metadata and independent submissions', () => {
    const input =
      configuredInput()

    const first =
      requireTarget(input)

    const second =
      requireTarget(input)

    input.configurations!
      .catalog!
      .items[0]
      .configuration
      .name = 'Renamed configuration'

    input.workspace!
      .baseline!
      .nodes[2]
      .name = 'changed.py'

    expect(first.configurationName)
      .toBe('Pricing script')

    expect(first.entryPointPath)
      .toBe('src/pricing.PY')

    expect(first.submission)
      .not.toBe(second.submission)

    expect(first.submission.parameters)
      .not.toBe(second.submission.parameters)

    expect(first.submission.datasets)
      .not.toBe(second.submission.datasets)
  })
})

// ============================================================
// 5. Workspace eligibility
// ============================================================

describe('Execution workspace eligibility', () => {
  it('rejects local-only projects', () => {
    expectBlocked(
      {
        ...directInput(),

        storage: 'local',
      },

      'SERVER_PROJECT_REQUIRED',
    )
  })

  it('does not resolve Stop as a new execution', () => {
    expectBlocked(
      {
        ...directInput(),

        action: {
          kind: 'stop',
        },
      },

      'UNSUPPORTED_ACTION',
    )
  })

  it('rejects invalid project identities', () => {
    expectBlocked(
      {
        ...directInput(),

        projectId: 'local-project',
      },

      'INVALID_PROJECT_ID',
    )
  })

  it('rejects an unavailable workspace', () => {
    expectBlocked(
      {
        ...directInput(),

        workspace: null,
      },

      'WORKSPACE_UNAVAILABLE',
    )
  })

  it.each([
    'idle',
    'loading',
    'saving',
    'error',
  ] as const)(
    'rejects a workspace in state %s',

    status => {
      const input =
        directInput()

      expectBlocked(
        {
          ...input,

          workspace: {
            ...input.workspace!,

            status,
          },
        },

        'WORKSPACE_NOT_READY',
      )
    },
  )

  it('rejects unresolved workspace conflicts', () => {
    const input =
      directInput()

    expectBlocked(
      {
        ...input,

        workspace: {
          ...input.workspace!,

          status: 'conflict',
        },
      },

      'WORKSPACE_RECONCILIATION_REQUIRED',
    )
  })

  it('rejects workspaces requiring reconciliation', () => {
    const input =
      directInput()

    expectBlocked(
      {
        ...input,

        workspace: {
          ...input.workspace!,

          requiresReload: true,
        },
      },

      'WORKSPACE_RECONCILIATION_REQUIRED',
    )
  })

  it('rejects a workspace belonging to another project', () => {
    const input =
      directInput()

    expectBlocked(
      {
        ...input,

        workspace: {
          ...input.workspace!,

          projectId: OTHER_ID,
        },
      },

      'WORKSPACE_PROJECT_MISMATCH',
    )
  })

  it('rejects a committed baseline belonging to another project', () => {
    const input =
      directInput()

    input.workspace!
      .baseline!
      .project.id = OTHER_ID

    expectBlocked(
      input,

      'WORKSPACE_PROJECT_MISMATCH',
    )
  })

  it('requires a committed revision', () => {
    const input =
      directInput()

    input.workspace!
      .baseline!
      .revision = null

    expectBlocked(
      input,

      'COMMITTED_REVISION_REQUIRED',
    )
  })

  it('rejects invalid committed revision metadata', () => {
    const input =
      directInput()

    input.workspace!
      .baseline!
      .revision!
      .archiveDigest = 'invalid-digest'

    expectBlocked(
      input,

      'INVALID_COMMITTED_REVISION',
    )
  })

  it('rejects a revision belonging to another project', () => {
    const input =
      directInput()

    input.workspace!
      .baseline!
      .revision!
      .projectId = OTHER_ID

    expectBlocked(
      input,

      'WORKSPACE_REVISION_MISMATCH',
    )
  })

  it('rejects a revision not matching the loaded head', () => {
    const input =
      directInput()

    input.workspace!
      .baseline!
      .project.currentRevisionId =
        OTHER_ID

    expectBlocked(
      input,

      'WORKSPACE_REVISION_MISMATCH',
    )
  })

  it('rejects inconsistent revision numbers', () => {
    const input =
      directInput()

    input.workspace!
      .baseline!
      .project.currentRevisionNumber = 6

    expectBlocked(
      input,

      'WORKSPACE_REVISION_MISMATCH',
    )
  })

  it('rejects explicitly dirty workspaces', () => {
    const input =
      directInput()

    expectBlocked(
      {
        ...input,

        workspace: {
          ...input.workspace!,

          dirty: true,
        },
      },

      'UNSAVED_WORKSPACE',
    )
  })

  it('detects unsaved edits even if the dirty flag is false', () => {
    const input =
      directInput()

    const file =
      input.workspace!.nodes.find(
        node => node.id === 'main',
      )

    if (file?.kind !== 'file') {
      throw new Error(
        'Expected the main Python file.',
      )
    }

    file.content =
      'print("unsaved source")'

    expectBlocked(
      input,

      'UNSAVED_WORKSPACE',
    )
  })

  it('rejects unsaved changes to other project files', () => {
    const input =
      directInput()

    const file =
      input.workspace!.nodes.find(
        node => node.id === 'pricing',
      )

    if (file?.kind !== 'file') {
      throw new Error(
        'Expected the pricing file.',
      )
    }

    file.content =
      'price = 200'

    expectBlocked(
      input,

      'UNSAVED_WORKSPACE',
    )
  })

  it('rejects newly created uncommitted Python files', () => {
    const input =
      directInput()

    input.workspace!.nodes.push({
      id: 'new-python',

      parentId: null,

      name: 'new.py',

      kind: 'file',

      content: 'print(1)',
    })

    expectBlocked(
      {
        ...input,

        action: {
          kind: 'run-file',

          fileId: 'new-python',
        },
      },

      'UNSAVED_WORKSPACE',
    )
  })

  it('rejects invalid committed source hierarchies', () => {
    const input =
      directInput()

    input.workspace!
      .baseline!
      .nodes[2]
      .parentId =
        'missing-parent'

    input.workspace!
      .nodes[2]
      .parentId =
        'missing-parent'

    expectBlocked(
      input,

      'INVALID_COMMITTED_WORKSPACE',
    )
  })
})

// ============================================================
// 6. Python entry-point eligibility
// ============================================================

describe('Committed Python entry points', () => {
  it.each([
    null,
    'missing',
    'readme',
    'src',
    'invalid identifier',
  ])(
    'rejects an invalid Python entry point: %s',

    fileId => {
      expectBlocked(
        {
          ...directInput(),

          action: {
            kind: 'run-file',

            fileId,
          },
        },

        'PYTHON_FILE_REQUIRED',
      )
    },
  )

  it('rejects excessively long entry-point paths', () => {
    const input =
      directInput()

    const nodes: WorkspaceNode[] = []

    let parentId: string | null = null

    for (
      let index = 0;
      index < 6;
      index++
    ) {
      const id = `folder-${index}`

      nodes.push({
        id,

        parentId,

        kind: 'folder',

        name: 'a'.repeat(100),
      })

      parentId = id
    }

    nodes.push({
      id: 'main',

      parentId,

      kind: 'file',

      name: 'main.py',

      content: 'print(1)',
    })

    expectBlocked(
      {
        ...input,

        workspace: {
          ...input.workspace!,

          nodes,

          baseline: {
            ...input.workspace!.baseline!,

            nodes:
              structuredClone(nodes),
          },
        },
      },

      'INVALID_ENTRY_POINT',
    )
  })
})

// ============================================================
// 7. Persisted configuration eligibility
// ============================================================

describe('Persisted execution configuration eligibility', () => {
  it('requires the server configuration catalog', () => {
    expectBlocked(
      {
        ...configuredInput(),

        configurations: null,
      },

      'CONFIGURATION_CATALOG_UNAVAILABLE',
    )
  })

  it('rejects a configuration catalog requiring refresh', () => {
    const input =
      configuredInput()

    expectBlocked(
      {
        ...input,

        configurations: {
          ...input.configurations!,

          requiresRefresh: true,
        },
      },

      'CONFIGURATION_CATALOG_NOT_READY',
    )
  })

  it('rejects a pending configuration mutation', () => {
    const input =
      configuredInput()

    expectBlocked(
      {
        ...input,

        configurations: {
          ...input.configurations!,

          status: 'mutating',
        },
      },

      'CONFIGURATION_CATALOG_NOT_READY',
    )
  })

  it('rejects stale configuration catalog revisions', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .currentRevisionId =
        OTHER_ID

    expectBlocked(
      input,

      'CONFIGURATION_REVISION_MISMATCH',
    )
  })

  it('requires a persisted configuration selection', () => {
    const input =
      configuredInput()

    expectBlocked(
      {
        ...input,

        configurations: {
          ...input.configurations!,

          activeConfigurationId: null,
        },
      },

      'CONFIGURATION_REQUIRED',
    )
  })

  it('rejects deleted or missing configuration selections', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items = []

    expectBlocked(
      input,

      'CONFIGURATION_NOT_FOUND',
    )
  })

  it('rejects a configuration belonging to another project', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .configuration
      .projectId = OTHER_ID

    expectBlocked(
      input,

      'CONFIGURATION_PROJECT_MISMATCH',
    )
  })

  it('rejects a stale selected configuration revision', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .workspaceRevisionId =
        OTHER_ID

    expectBlocked(
      input,

      'CONFIGURATION_REVISION_MISMATCH',
    )
  })

  it('rejects an unavailable configured Python file', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .entryPoint = {
        status: 'missing',

        path: null,

        isAvailable: false,
      }

    expectBlocked(
      input,

      'CONFIGURATION_ENTRY_POINT_UNAVAILABLE',
    )
  })

  it('rejects inconsistent configured entry-point paths', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .entryPoint
      .path = 'different.py'

    expectBlocked(
      input,

      'CONFIGURATION_PATH_MISMATCH',
    )
  })

  it.each([
    'research',
    'model',
    'backtest',
    'simulation',
  ] as const)(
    'rejects unsupported execution mode %s',

    mode => {
      const input =
        configuredInput()

      input.configurations!
        .catalog!
        .items[0]
        .configuration
        .mode = mode

      expectBlocked(
        input,

        'UNSUPPORTED_EXECUTION_MODE',
      )
    },
  )

  it('rejects non-empty bound parameters', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .configuration
      .parameters = {
        lookback: 252,
      }

    expectBlocked(
      input,

      'UNSUPPORTED_PARAMETER_BINDING',
    )
  })

  it('rejects malformed environment profile identities', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .configuration
      .environmentProfileId =
        'invalid profile'

    expectBlocked(
      input,

      'INVALID_ENVIRONMENT_PROFILE',
    )
  })

  it('rejects unsupported resource profiles', () => {
    const input =
      configuredInput()

    input.configurations!
      .catalog!
      .items[0]
      .configuration
      .resourceProfileId =
        'high-memory'

    expectBlocked(
      input,

      'UNSUPPORTED_RESOURCE_PROFILE',
    )
  })
})

describe('Persisted native working directory', () => {
  it('binds a configured existing folder without changing the entry-point identity', () => {
    const input = configuredInput()
    input.configurations!.catalog!.items[0].configuration.workingDirectory = 'src'
    const target = requireTarget(input)
    expect(target.submission.workingDirectory).toBe('src')
    expect(target.entryPointPath).toBe('src/pricing.PY')
  })

  it('blocks a configuration whose working directory was removed', () => {
    const input = configuredInput()
    input.configurations!.catalog!.items[0].configuration.workingDirectory = 'deleted'
    expectBlocked(input, 'CONFIGURATION_ENTRY_POINT_UNAVAILABLE')
  })

  it('keeps direct Run File rooted at the project', () => {
    expect(requireTarget(directInput()).submission.workingDirectory).toBeUndefined()
  })
})

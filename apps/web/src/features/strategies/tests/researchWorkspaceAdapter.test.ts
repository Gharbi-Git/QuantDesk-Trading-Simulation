import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  areWorkspaceNodesEqual,
  createResearchWorkspaceAdapter,
  createWorkspaceSaveRequest,
  decodeServerWorkspace,
  decodeServerWorkspaceNodes,
  decodeWorkspaceSaveResult,
  encodeServerWorkspaceNodes,
  validateWorkspaceRevision,
} from '../api/researchWorkspaceAdapter'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ServerWorkspaceSnapshot,
  ServerWorkspaceTransport,
} from '../api/researchWorkspaceAdapter'

import type {
  ResearchProjectResponse,
  ResearchWorkspaceRevisionResponse,
  ResearchWorkspaceSaveResponse,
} from '../api/researchContracts'

import type {
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const REVISION_ID =
  '22222222-2222-4222-8222-222222222222'

const NEXT_REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

const OTHER_PROJECT_ID =
  '44444444-4444-4444-8444-444444444444'

const TIMESTAMP =
  '2026-12-02T10:00:00Z'

function project(
  overrides: Partial<ResearchProjectResponse> = {},
): ResearchProjectResponse {
  return {
    id: PROJECT_ID,
    name: 'Quantitative Research',
    template: 'modular',
    blueprintVersion: '1.0',

    currentRevisionId: REVISION_ID,
    currentRevisionNumber: 1,
    version: 5,

    createdAtUtc: TIMESTAMP,
    updatedAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function revision(
  overrides: Partial<ResearchWorkspaceRevisionResponse> = {},
): ResearchWorkspaceRevisionResponse {
  return {
    id: REVISION_ID,
    projectId: PROJECT_ID,

    revisionNumber: 1,
    formatVersion: '1.0',

    archiveDigest:
      `sha256:${'a'.repeat(64)}`,

    compressedSizeBytes: 500,
    uncompressedSizeBytes: 1200,
    entryCount: 4,

    createdAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function workspaceNodes(): WorkspaceNode[] {
  return [
    {
      id: 'src',
      parentId: null,
      name: 'src',
      kind: 'folder',
    },
    {
      id: 'main',
      parentId: 'src',
      name: 'main.py',
      kind: 'file',
      content: 'print("QuantDesk")\n',
    },
    {
      id: 'readme',
      parentId: null,
      name: 'README.md',
      kind: 'file',
      content: '# Quantitative Research\n',
    },
  ]
}

function baseline(): ServerWorkspaceSnapshot {
  return {
    project: project(),
    revision: revision(),
    nodes: workspaceNodes(),
  }
}

function changedNodes(): WorkspaceNode[] {
  return workspaceNodes().map(
    (node) =>
      node.kind === 'file'
      && node.id === 'main'
        ? {
            ...node,
            content: 'print("Updated research")\n',
          }
        : node,
  )
}

function workspaceResponse() {
  return {
    project: project(),
    revision: revision(),

    workspace: {
      nodes: encodeServerWorkspaceNodes(
        workspaceNodes(),
      ),
    },
  }
}

function saveResponse(): ResearchWorkspaceSaveResponse {
  return {
    project: project({
      version: 6,
      currentRevisionId: NEXT_REVISION_ID,
      currentRevisionNumber: 2,
    }),

    revision: revision({
      id: NEXT_REVISION_ID,
      revisionNumber: 2,
      archiveDigest:
        `sha256:${'b'.repeat(64)}`,
    }),

    createdNewRevision: true,
  }
}

function setup() {
  const api = {
    getWorkspace:
      vi.fn<
        ServerWorkspaceTransport['getWorkspace']
      >(),

    saveWorkspace:
      vi.fn<
        ServerWorkspaceTransport['saveWorkspace']
      >(),
  }

  const adapter =
    createResearchWorkspaceAdapter(api)

  return {
    api,
    adapter,
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void

  const promise = new Promise<T>(
    (resolvePromise) => {
      resolve = resolvePromise
    },
  )

  return {
    promise,
    resolve,
  }
}

// ============================================================
// 2. Workspace node conversion
// ============================================================

describe('Server workspace node conversion', () => {
  it('encodes explicit null content for folders', () => {
    const encoded =
      encodeServerWorkspaceNodes(
        workspaceNodes(),
      )

    expect(encoded[0]).toEqual({
      id: 'src',
      parentId: null,
      name: 'src',
      kind: 'folder',
      content: null,
    })
  })

  it('preserves file contents exactly', () => {
    const encoded =
      encodeServerWorkspaceNodes(
        workspaceNodes(),
      )

    expect(encoded[1]).toEqual({
      id: 'main',
      parentId: 'src',
      name: 'main.py',
      kind: 'file',
      content: 'print("QuantDesk")\n',
    })
  })

  it('removes HTTP content from editor folders', () => {
    const decoded =
      decodeServerWorkspaceNodes(
        encodeServerWorkspaceNodes(
          workspaceNodes(),
        ),
      )

    expect(decoded[0]).not.toHaveProperty(
      'content',
    )
  })

  it('round-trips an entire workspace', () => {
    const original = workspaceNodes()

    expect(
      decodeServerWorkspaceNodes(
        encodeServerWorkspaceNodes(original),
      ),
    ).toEqual(original)
  })

  it('preserves empty files', () => {
    const nodes: WorkspaceNode[] = [
      {
        id: 'empty',
        parentId: null,
        name: 'empty.py',
        kind: 'file',
        content: '',
      },
    ]

    expect(
      decodeServerWorkspaceNodes(
        encodeServerWorkspaceNodes(nodes),
      ),
    ).toEqual(nodes)
  })

  it('preserves Unicode and original line endings', () => {
    const nodes: WorkspaceNode[] = [
      {
        id: 'unicode',
        parentId: null,
        name: 'analyse.py',
        kind: 'file',
        content:
          '# Analyse financière 📈\r\nprint("日本語")\r\n',
      },
    ]

    expect(
      decodeServerWorkspaceNodes(
        encodeServerWorkspaceNodes(nodes),
      ),
    ).toEqual(nodes)
  })

  it('supports a completely empty workspace', () => {
    expect(
      encodeServerWorkspaceNodes([]),
    ).toEqual([])

    expect(
      decodeServerWorkspaceNodes([]),
    ).toEqual([])
  })

  it('returns independent node objects', () => {
    const original = workspaceNodes()

    const decoded =
      decodeServerWorkspaceNodes(
        encodeServerWorkspaceNodes(original),
      )

    expect(decoded).not.toBe(original)

    expect(decoded[0]).not.toBe(original[0])

    decoded[0].name = 'changed'

    expect(original[0].name).toBe('src')
  })

  it('excludes unknown HTTP node properties', () => {
    const decoded =
      decodeServerWorkspaceNodes([
        {
          id: 'main',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: '',
          unexpectedProperty: 'ignored',
        },
      ])

    expect(decoded[0]).not.toHaveProperty(
      'unexpectedProperty',
    )
  })
})

// ============================================================
// 3. Invalid workspace structures
// ============================================================

describe('Server workspace structural validation', () => {
  it.each([
    null,
    undefined,
    {},
    'invalid',
    42,
  ])(
    'rejects invalid node collections %#',
    (value) => {
      expect(() =>
        decodeServerWorkspaceNodes(value),
      ).toThrow(ResearchApiError)
    },
  )

  it('rejects missing folder content', () => {
    expect(() =>
      decodeServerWorkspaceNodes([
        {
          id: 'folder',
          parentId: null,
          name: 'src',
          kind: 'folder',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects non-null folder content', () => {
    expect(() =>
      decodeServerWorkspaceNodes([
        {
          id: 'folder',
          parentId: null,
          name: 'src',
          kind: 'folder',
          content: 'invalid',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects null file content', () => {
    expect(() =>
      decodeServerWorkspaceNodes([
        {
          id: 'main',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: null,
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects unsupported node kinds', () => {
    expect(() =>
      decodeServerWorkspaceNodes([
        {
          id: 'link',
          parentId: null,
          name: 'link.py',
          kind: 'symlink',
          content: null,
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects duplicate node identifiers', () => {
    const nodes = workspaceNodes()

    expect(() =>
      encodeServerWorkspaceNodes([
        ...nodes,
        { ...nodes[0] },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects orphaned nodes', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'main',
          parentId: 'missing',
          name: 'main.py',
          kind: 'file',
          content: '',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects a file used as a parent', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'main',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: '',
        },
        {
          id: 'child',
          parentId: 'main',
          name: 'child.py',
          kind: 'file',
          content: '',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects circular folder hierarchies', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'a',
          parentId: 'b',
          name: 'a',
          kind: 'folder',
        },
        {
          id: 'b',
          parentId: 'a',
          name: 'b',
          kind: 'folder',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects duplicate sibling names', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'a',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: '',
        },
        {
          id: 'b',
          parentId: null,
          name: 'MAIN.py',
          kind: 'file',
          content: '',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects invalid portable node identifiers', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'invalid/id',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: '',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects non-NFC names', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'main',
          parentId: null,
          name: 'cafe\u0301.py',
          kind: 'file',
          content: '',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects isolated UTF-16 surrogate code units', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'main',
          parentId: null,
          name: 'main.py',
          kind: 'file',
          content: '\ud800',
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects files larger than 2 MiB', () => {
    expect(() =>
      encodeServerWorkspaceNodes([
        {
          id: 'large',
          parentId: null,
          name: 'large.py',
          kind: 'file',
          content:
            'a'.repeat(2 * 1024 * 1024 + 1),
        },
      ]),
    ).toThrow(ResearchApiError)
  })

  it('rejects workspaces exceeding 511 nodes', () => {
    const nodes: WorkspaceNode[] =
      Array.from(
        { length: 512 },
        (_, index) => ({
          id: `file-${index}`,
          parentId: null,
          name: `file-${index}.py`,
          kind: 'file',
          content: '',
        }),
      )

    expect(() =>
      encodeServerWorkspaceNodes(nodes),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 4. Logical workspace equality
// ============================================================

describe('Server workspace equality', () => {
  it('recognizes identical workspaces', () => {
    expect(
      areWorkspaceNodesEqual(
        workspaceNodes(),
        workspaceNodes(),
      ),
    ).toBe(true)
  })

  it('ignores array ordering', () => {
    expect(
      areWorkspaceNodesEqual(
        workspaceNodes(),
        workspaceNodes().reverse(),
      ),
    ).toBe(true)
  })

  it('detects source content changes', () => {
    expect(
      areWorkspaceNodesEqual(
        workspaceNodes(),
        changedNodes(),
      ),
    ).toBe(false)
  })

  it('detects renamed files', () => {
    const original = workspaceNodes()

    const renamed = workspaceNodes()

    renamed[1].name = 'research.py'

    expect(
      areWorkspaceNodesEqual(
        original,
        renamed,
      ),
    ).toBe(false)
  })

  it('detects moved files', () => {
    const moved = workspaceNodes()

    moved[1].parentId = null

    expect(
      areWorkspaceNodesEqual(
        workspaceNodes(),
        moved,
      ),
    ).toBe(false)
  })

  it('detects removed files', () => {
    expect(
      areWorkspaceNodesEqual(
        workspaceNodes(),
        workspaceNodes().slice(0, 2),
      ),
    ).toBe(false)
  })

  it('detects changed stable identifiers', () => {
    const changed = workspaceNodes()

    changed[1].id = 'new-main'

    expect(
      areWorkspaceNodesEqual(
        workspaceNodes(),
        changed,
      ),
    ).toBe(false)
  })

  it('rejects duplicate identifiers in equality comparisons', () => {
    const nodes = workspaceNodes()

    expect(
      areWorkspaceNodesEqual(
        [nodes[0], nodes[0]],
        [nodes[0], nodes[1]],
      ),
    ).toBe(false)
  })

  it('recognizes empty workspace equality', () => {
    expect(
      areWorkspaceNodesEqual([], []),
    ).toBe(true)
  })
})

// ============================================================
// 5. Revision metadata validation
// ============================================================

describe('Server workspace revision validation', () => {
  it('accepts valid revision metadata', () => {
    expect(
      validateWorkspaceRevision(
        revision(),
      ),
    ).toEqual(revision())
  })

  it.each([
    0,
    -1,
    1.5,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects invalid revision number %s',
    (revisionNumber) => {
      expect(() =>
        validateWorkspaceRevision(
          revision({ revisionNumber }),
        ),
      ).toThrow(ResearchApiError)
    },
  )

  it('rejects an unsupported archive format', () => {
    expect(() =>
      validateWorkspaceRevision(
        revision({
          formatVersion: '2.0',
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an invalid SHA-256 digest', () => {
    expect(() =>
      validateWorkspaceRevision(
        revision({
          archiveDigest: 'invalid-digest',
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects zero compressed archive size', () => {
    expect(() =>
      validateWorkspaceRevision(
        revision({
          compressedSizeBytes: 0,
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an oversized compressed archive', () => {
    expect(() =>
      validateWorkspaceRevision(
        revision({
          compressedSizeBytes:
            8 * 1024 * 1024 + 1,
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an excessive compression ratio', () => {
    expect(() =>
      validateWorkspaceRevision(
        revision({
          compressedSizeBytes: 10,
          uncompressedSizeBytes: 2000,
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects excessive archive entries', () => {
    expect(() =>
      validateWorkspaceRevision(
        revision({
          entryCount: 513,
        }),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects invalid timestamps', () => {
    expect(() =>
      validateWorkspaceRevision(
        revision({
          createdAtUtc: 'invalid-date',
        }),
      ),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 6. Loaded workspace consistency
// ============================================================

describe('Server workspace response decoding', () => {
  it('decodes a valid current workspace', () => {
    expect(
      decodeServerWorkspace(
        workspaceResponse(),
        PROJECT_ID,
      ),
    ).toEqual(baseline())
  })

  it('accepts a project without a saved revision', () => {
    const emptyProject = project({
      currentRevisionId: null,
      currentRevisionNumber: 0,
    })

    expect(
      decodeServerWorkspace(
        {
          project: emptyProject,
          revision: null,
          workspace: {
            nodes: [],
          },
        },
        PROJECT_ID,
      ),
    ).toEqual({
      project: emptyProject,
      revision: null,
      nodes: [],
    })
  })

  it('rejects source without a saved revision', () => {
    expect(() =>
      decodeServerWorkspace(
        {
          project: project({
            currentRevisionId: null,
            currentRevisionNumber: 0,
          }),

          revision: null,

          workspace: {
            nodes: encodeServerWorkspaceNodes(
              workspaceNodes(),
            ),
          },
        },
        PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a different project ID', () => {
    expect(() =>
      decodeServerWorkspace(
        workspaceResponse(),
        OTHER_PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a revision belonging to another project', () => {
    expect(() =>
      decodeServerWorkspace(
        {
          ...workspaceResponse(),

          revision: revision({
            projectId: OTHER_PROJECT_ID,
          }),
        },
        PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a mismatched revision pointer', () => {
    expect(() =>
      decodeServerWorkspace(
        {
          ...workspaceResponse(),

          revision: revision({
            id: NEXT_REVISION_ID,
          }),
        },
        PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a mismatched revision number', () => {
    expect(() =>
      decodeServerWorkspace(
        {
          ...workspaceResponse(),

          revision: revision({
            revisionNumber: 2,
          }),
        },
        PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a missing current revision', () => {
    expect(() =>
      decodeServerWorkspace(
        {
          ...workspaceResponse(),
          revision: null,
        },
        PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects missing workspace content', () => {
    expect(() =>
      decodeServerWorkspace(
        {
          project: project(),
          revision: revision(),
        },
        PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 7. Save request construction
// ============================================================

describe('Server workspace save request', () => {
  it('preserves the observed revision ID', () => {
    const request =
      createWorkspaceSaveRequest(
        REVISION_ID,
        workspaceNodes(),
      )

    expect(request).toEqual({
      expectedRevisionId: REVISION_ID,

      workspace: {
        nodes: encodeServerWorkspaceNodes(
          workspaceNodes(),
        ),
      },
    })
  })

  it('supports a first save without a previous revision', () => {
    expect(
      createWorkspaceSaveRequest(
        null,
        [],
      ),
    ).toEqual({
      expectedRevisionId: null,

      workspace: {
        nodes: [],
      },
    })
  })

  it('rejects an invalid expected revision ID', () => {
    expect(() =>
      createWorkspaceSaveRequest(
        'invalid-revision',
        workspaceNodes(),
      ),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 8. Workspace save receipts
// ============================================================

describe('Server workspace save receipt validation', () => {
  it('accepts a correctly advanced revision', () => {
    const result =
      decodeWorkspaceSaveResult(
        saveResponse(),
        baseline(),
        changedNodes(),
      )

    expect(result).toEqual({
      project: saveResponse().project,
      revision: saveResponse().revision,
      nodes: changedNodes(),
      createdNewRevision: true,
    })
  })

  it('accepts an unchanged no-op save', () => {
    const result =
      decodeWorkspaceSaveResult(
        {
          project: project(),
          revision: revision(),
          createdNewRevision: false,
        },
        baseline(),
        workspaceNodes(),
      )

    expect(result.createdNewRevision)
      .toBe(false)

    expect(result.revision.id)
      .toBe(REVISION_ID)
  })

  it('accepts a first saved revision', () => {
    const emptyBaseline: ServerWorkspaceSnapshot = {
      project: project({
        currentRevisionId: null,
        currentRevisionNumber: 0,
        version: 0,
      }),

      revision: null,
      nodes: [],
    }

    const result =
      decodeWorkspaceSaveResult(
        {
          project: project({
            version: 1,
          }),

          revision: revision(),
          createdNewRevision: true,
        },
        emptyBaseline,
        workspaceNodes(),
      )

    expect(result.revision.revisionNumber)
      .toBe(1)
  })

  it('rejects a no-op receipt when source changed', () => {
    expect(() =>
      decodeWorkspaceSaveResult(
        {
          project: project(),
          revision: revision(),
          createdNewRevision: false,
        },
        baseline(),
        changedNodes(),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a new revision that reuses the previous ID', () => {
    expect(() =>
      decodeWorkspaceSaveResult(
        {
          project: project({
            version: 6,
            currentRevisionNumber: 2,
          }),

          revision: revision({
            revisionNumber: 2,
          }),

          createdNewRevision: true,
        },
        baseline(),
        changedNodes(),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a skipped revision number', () => {
    expect(() =>
      decodeWorkspaceSaveResult(
        {
          project: project({
            version: 6,
            currentRevisionId: NEXT_REVISION_ID,
            currentRevisionNumber: 3,
          }),

          revision: revision({
            id: NEXT_REVISION_ID,
            revisionNumber: 3,
          }),

          createdNewRevision: true,
        },
        baseline(),
        changedNodes(),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects an outdated project version', () => {
    expect(() =>
      decodeWorkspaceSaveResult(
        {
          ...saveResponse(),

          project: {
            ...saveResponse().project,
            version: 4,
          },
        },
        baseline(),
        changedNodes(),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a no-op receipt with a changed archive digest', () => {
    expect(() =>
      decodeWorkspaceSaveResult(
        {
          project: project(),

          revision: revision({
            archiveDigest:
              `sha256:${'c'.repeat(64)}`,
          }),

          createdNewRevision: false,
        },
        baseline(),
        workspaceNodes(),
      ),
    ).toThrow(ResearchApiError)
  })

  it('rejects a missing revision creation flag', () => {
    expect(() =>
      decodeWorkspaceSaveResult(
        {
          project: project(),
          revision: revision(),
        },
        baseline(),
        workspaceNodes(),
      ),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 9. Workspace adapter loading
// ============================================================

describe('Research workspace adapter loading', () => {
  it('loads a workspace through the existing API client', async () => {
    const { api, adapter } = setup()

    api.getWorkspace.mockResolvedValueOnce(
      workspaceResponse(),
    )

    await expect(
      adapter.load(PROJECT_ID),
    ).resolves.toEqual(baseline())

    expect(api.getWorkspace)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        undefined,
      )
  })

  it('rejects local project identifiers', async () => {
    const { api, adapter } = setup()

    await expect(
      adapter.load('momentum'),
    ).rejects.toMatchObject({
      code: 'INVALID_WORKSPACE_REQUEST',
    })

    expect(api.getWorkspace)
      .not.toHaveBeenCalled()
  })

  it('preserves backend authorization failures', async () => {
    const { api, adapter } = setup()

    const error = new ResearchApiError(
      403,
      'FORBIDDEN',
      'Access denied.',
    )

    api.getWorkspace.mockRejectedValueOnce(
      error,
    )

    await expect(
      adapter.load(PROJECT_ID),
    ).rejects.toBe(error)
  })

  it('does not start a cancelled load', async () => {
    const { api, adapter } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      adapter.load(
        PROJECT_ID,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.getWorkspace)
      .not.toHaveBeenCalled()
  })
})

// ============================================================
// 10. Workspace adapter saving
// ============================================================

describe('Research workspace adapter saving', () => {
  it('saves the complete source snapshot', async () => {
    const { api, adapter } = setup()

    api.saveWorkspace.mockResolvedValueOnce(
      saveResponse(),
    )

    const result = await adapter.save(
      baseline(),
      changedNodes(),
    )

    expect(api.saveWorkspace)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        createWorkspaceSaveRequest(
          REVISION_ID,
          changedNodes(),
        ),

        undefined,
      )

    expect(result.nodes)
      .toEqual(changedNodes())
  })

  it('preserves concurrency conflicts without retrying', async () => {
    const { api, adapter } = setup()

    const error = new ResearchApiError(
      409,
      'WORKSPACE_REVISION_CONFLICT',
      'The workspace has changed.',
    )

    api.saveWorkspace.mockRejectedValueOnce(
      error,
    )

    await expect(
      adapter.save(
        baseline(),
        changedNodes(),
      ),
    ).rejects.toBe(error)

    expect(api.saveWorkspace)
      .toHaveBeenCalledTimes(1)
  })

  it('preserves archive limit errors', async () => {
    const { api, adapter } = setup()

    const error = new ResearchApiError(
      413,
      'WORKSPACE_ARCHIVE_LIMIT_EXCEEDED',
      'Archive too large.',
    )

    api.saveWorkspace.mockRejectedValueOnce(
      error,
    )

    await expect(
      adapter.save(
        baseline(),
        changedNodes(),
      ),
    ).rejects.toBe(error)
  })

  it('does not save an invalid baseline', async () => {
    const { api, adapter } = setup()

    const invalidBaseline = baseline()

    invalidBaseline.revision = revision({
      projectId: OTHER_PROJECT_ID,
    })

    await expect(
      adapter.save(
        invalidBaseline,
        changedNodes(),
      ),
    ).rejects.toBeInstanceOf(
      ResearchApiError,
    )

    expect(api.saveWorkspace)
      .not.toHaveBeenCalled()
  })

  it('does not save after cancellation', async () => {
    const { api, adapter } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      adapter.save(
        baseline(),
        changedNodes(),
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.saveWorkspace)
      .not.toHaveBeenCalled()
  })

  it('captures the exact submitted source before awaiting the server', async () => {
    const { api, adapter } = setup()

    const pending =
      deferred<ResearchWorkspaceSaveResponse>()

    api.saveWorkspace.mockReturnValueOnce(
      pending.promise,
    )

    const workingCopy = changedNodes()

    const expectedSavedSource =
      changedNodes()

    const saving = adapter.save(
      baseline(),
      workingCopy,
    )

    // The user continues editing while the request
    // is still in progress.
    const main = workingCopy.find(
      (node) => node.id === 'main',
    )

    if (main?.kind === 'file') {
      main.content =
        'print("Further unsaved changes")\n'
    }

    pending.resolve(saveResponse())

    const result = await saving

    expect(result.nodes)
      .toEqual(expectedSavedSource)

    expect(result.nodes)
      .not.toEqual(workingCopy)
  })

  it('does not mutate the supplied workspace baseline', async () => {
    const { api, adapter } = setup()

    const original = baseline()

    api.saveWorkspace.mockResolvedValueOnce(
      saveResponse(),
    )

    await adapter.save(
      original,
      changedNodes(),
    )

    expect(original).toEqual(baseline())
  })

  it('forwards cancellation signals to the API', async () => {
    const { api, adapter } = setup()

    const controller =
      new AbortController()

    api.saveWorkspace.mockResolvedValueOnce(
      saveResponse(),
    )

    await adapter.save(
      baseline(),
      changedNodes(),
      controller.signal,
    )

    expect(api.saveWorkspace)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        expect.any(Object),
        controller.signal,
      )
  })
})
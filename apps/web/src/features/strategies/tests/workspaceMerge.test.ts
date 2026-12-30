import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  areMergeNodesEqual,
  findWorkspaceStructuralConflicts,
  mergeResearchWorkspaces,
} from '../types/workspaceMerge'

import type {
  WorkspaceMergeChoice,
} from '../types/workspaceMerge'

import type {
  WorkspaceFile,
  WorkspaceFolder,
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Fixtures
// ============================================================

function file(
  id: string,
  name: string,
  content = '',
  parentId: string | null = null,
): WorkspaceFile {
  return {
    id,
    name,
    kind: 'file',
    content,
    parentId,
  }
}

function folder(
  id: string,
  name: string,
  parentId: string | null = null,
): WorkspaceFolder {
  return {
    id,
    name,
    kind: 'folder',
    parentId,
  }
}

function original(): WorkspaceNode[] {
  return [
    folder(
      'src',
      'src',
    ),

    file(
      'main',
      'main.py',
      'capital = 100000\n',
      'src',
    ),

    file(
      'signals',
      'signals.py',
      'lookback = 20\n',
      'src',
    ),

    file(
      'risk',
      'risk.py',
      'max_risk = 0.01\n',
      'src',
    ),
  ]
}

function changeSource(
  nodes: WorkspaceNode[],
  id: string,
  content: string,
): WorkspaceNode[] {
  return nodes.map(
    (node) =>
      node.id === id
      && node.kind === 'file'
        ? {
            ...node,
            content,
          }
        : node,
  )
}

function choices(
  entries: Array<
    [string, WorkspaceMergeChoice]
  >,
): Map<string, WorkspaceMergeChoice> {
  return new Map(entries)
}

// ============================================================
// 2. Logical node comparison
// ============================================================

describe('Workspace merge node equality', () => {
  it('recognizes identical file nodes', () => {
    expect(
      areMergeNodesEqual(
        file('main', 'main.py', 'x = 1'),
        file('main', 'main.py', 'x = 1'),
      ),
    ).toBe(true)
  })

  it('recognizes identical folders', () => {
    expect(
      areMergeNodesEqual(
        folder('src', 'src'),
        folder('src', 'src'),
      ),
    ).toBe(true)
  })

  it('recognizes deletion on both sides', () => {
    expect(
      areMergeNodesEqual(null, null),
    ).toBe(true)
  })

  it('distinguishes deleted and existing files', () => {
    expect(
      areMergeNodesEqual(
        file('main', 'main.py'),
        null,
      ),
    ).toBe(false)
  })

  it('detects source changes', () => {
    expect(
      areMergeNodesEqual(
        file('main', 'main.py', 'x = 1'),
        file('main', 'main.py', 'x = 2'),
      ),
    ).toBe(false)
  })

  it('detects renamed files', () => {
    expect(
      areMergeNodesEqual(
        file('main', 'main.py'),
        file('main', 'strategy.py'),
      ),
    ).toBe(false)
  })

  it('detects moved files', () => {
    expect(
      areMergeNodesEqual(
        file('main', 'main.py'),
        file('main', 'main.py', '', 'src'),
      ),
    ).toBe(false)
  })

  it('detects different node identifiers', () => {
    expect(
      areMergeNodesEqual(
        file('first', 'main.py'),
        file('second', 'main.py'),
      ),
    ).toBe(false)
  })

  it('detects node kind changes', () => {
    expect(
      areMergeNodesEqual(
        file('item', 'item'),
        folder('item', 'item'),
      ),
    ).toBe(false)
  })

  it('preserves line-ending differences', () => {
    expect(
      areMergeNodesEqual(
        file('main', 'main.py', 'x = 1\n'),
        file('main', 'main.py', 'x = 1\r\n'),
      ),
    ).toBe(false)
  })
})

// ============================================================
// 3. Automatic three-way merges
// ============================================================

describe('Automatic workspace merging', () => {
  it('merges three empty workspaces', () => {
    expect(
      mergeResearchWorkspaces(
        [],
        [],
        [],
      ),
    ).toEqual({
      status: 'merged',
      nodes: [],
    })
  })

  it('merges unchanged workspaces', () => {
    const result =
      mergeResearchWorkspaces(
        original(),
        original(),
        original(),
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(result.nodes)
        .toHaveLength(4)

      expect(result.nodes)
        .toEqual(
          expect.arrayContaining(original()),
        )
    }
  })

  it('accepts local-only source changes', () => {
    const base = original()

    const local = changeSource(
      base,
      'signals',
      'lookback = 50\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        base,
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(result.nodes)
        .toContainEqual(
          file(
            'signals',
            'signals.py',
            'lookback = 50\n',
            'src',
          ),
        )
    }
  })

  it('accepts server-only source changes', () => {
    const base = original()

    const server = changeSource(
      base,
      'risk',
      'max_risk = 0.02\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        base,
        server,
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(result.nodes)
        .toContainEqual(
          file(
            'risk',
            'risk.py',
            'max_risk = 0.02\n',
            'src',
          ),
        )
    }
  })

  it('combines independent research file edits', () => {
    const base = original()

    const local = changeSource(
      base,
      'signals',
      'lookback = 50\n',
    )

    const server = changeSource(
      base,
      'risk',
      'max_risk = 0.02\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(result.nodes)
        .toContainEqual(
          file(
            'signals',
            'signals.py',
            'lookback = 50\n',
            'src',
          ),
        )

      expect(result.nodes)
        .toContainEqual(
          file(
            'risk',
            'risk.py',
            'max_risk = 0.02\n',
            'src',
          ),
        )
    }
  })

  it('accepts identical modifications to the same file', () => {
    const base = original()

    const changed = changeSource(
      base,
      'main',
      'capital = 200000\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        changed,
        changed,
      )

    expect(result.status)
      .toBe('merged')
  })

  it('combines independently added files', () => {
    const result =
      mergeResearchWorkspaces(
        [],

        [
          file(
            'local-file',
            'signals.py',
          ),
        ],

        [
          file(
            'server-file',
            'risk.py',
          ),
        ],
      )

    expect(result).toEqual({
      status: 'merged',

      nodes: [
        file(
          'local-file',
          'signals.py',
        ),

        file(
          'server-file',
          'risk.py',
        ),
      ],
    })
  })

  it('accepts identical additions', () => {
    const added = [
      file(
        'main',
        'main.py',
        'print("Research")',
      ),
    ]

    expect(
      mergeResearchWorkspaces(
        [],
        added,
        added,
      ),
    ).toEqual({
      status: 'merged',
      nodes: added,
    })
  })

  it('accepts a local deletion when the server is unchanged', () => {
    const base = original()

    const local = base.filter(
      (node) => node.id !== 'risk',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        base,
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(
        result.nodes.some(
          (node) => node.id === 'risk',
        ),
      ).toBe(false)
    }
  })

  it('accepts a server deletion when local is unchanged', () => {
    const base = original()

    const server = base.filter(
      (node) => node.id !== 'risk',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        base,
        server,
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(
        result.nodes.some(
          (node) => node.id === 'risk',
        ),
      ).toBe(false)
    }
  })

  it('accepts deletion on both sides', () => {
    const base = [
      file('main', 'main.py'),
    ]

    expect(
      mergeResearchWorkspaces(
        base,
        [],
        [],
      ),
    ).toEqual({
      status: 'merged',
      nodes: [],
    })
  })

  it('combines a folder rename with an independent child edit', () => {
    const base = original()

    const local = base.map(
      (node) =>
        node.id === 'src'
          ? {
              ...node,
              name: 'research',
            }
          : node,
    )

    const server = changeSource(
      base,
      'signals',
      'lookback = 100\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(result.nodes)
        .toContainEqual(
          folder(
            'src',
            'research',
          ),
        )

      expect(result.nodes)
        .toContainEqual(
          file(
            'signals',
            'signals.py',
            'lookback = 100\n',
            'src',
          ),
        )
    }
  })
})

// ============================================================
// 4. Direct node conflicts
// ============================================================

describe('Workspace node conflicts', () => {
  it('detects divergent edits to the same Python file', () => {
    const base = original()

    const local = changeSource(
      base,
      'signals',
      'lookback = 50\n',
    )

    const server = changeSource(
      base,
      'signals',
      'lookback = 100\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [
        {
          nodeId: 'signals',

          kind: 'concurrent-modify',

          base: {
            content: 'lookback = 20\n',
          },

          local: {
            content: 'lookback = 50\n',
          },

          server: {
            content: 'lookback = 100\n',
          },
        },
      ],

      structuralConflicts: [],
    })
  })

  it('detects a local deletion versus server modification', () => {
    const base = [
      file(
        'main',
        'main.py',
        'x = 1',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        base,

        [],

        [
          file(
            'main',
            'main.py',
            'x = 2',
          ),
        ],
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [
        {
          nodeId: 'main',
          kind: 'delete-modify',
          local: null,
        },
      ],
    })
  })

  it('detects a local modification versus server deletion', () => {
    const base = [
      file(
        'main',
        'main.py',
        'x = 1',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        base,

        [
          file(
            'main',
            'main.py',
            'x = 2',
          ),
        ],

        [],
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [
        {
          nodeId: 'main',
          kind: 'modify-delete',
          server: null,
        },
      ],
    })
  })

  it('detects divergent additions with the same identifier', () => {
    const result =
      mergeResearchWorkspaces(
        [],

        [
          file(
            'main',
            'main.py',
            'x = 1',
          ),
        ],

        [
          file(
            'main',
            'main.py',
            'x = 2',
          ),
        ],
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [
        {
          nodeId: 'main',
          kind: 'concurrent-add',
          base: null,
        },
      ],
    })
  })

  it('detects competing file renames', () => {
    const result =
      mergeResearchWorkspaces(
        [
          file(
            'main',
            'main.py',
          ),
        ],

        [
          file(
            'main',
            'strategy.py',
          ),
        ],

        [
          file(
            'main',
            'research.py',
          ),
        ],
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [
        {
          nodeId: 'main',
          kind: 'concurrent-modify',
        },
      ],
    })
  })

  it('conservatively detects a rename versus a source edit', () => {
    const result =
      mergeResearchWorkspaces(
        [
          file(
            'main',
            'main.py',
            'x = 1',
          ),
        ],

        [
          file(
            'main',
            'strategy.py',
            'x = 1',
          ),
        ],

        [
          file(
            'main',
            'main.py',
            'x = 2',
          ),
        ],
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [
        {
          nodeId: 'main',
          kind: 'concurrent-modify',
        },
      ],
    })
  })

  it('reports all unresolved direct conflicts', () => {
    const base = original()

    const local = changeSource(
      changeSource(
        base,
        'signals',
        'lookback = 50\n',
      ),

      'risk',
      'max_risk = 0.02\n',
    )

    const server = changeSource(
      changeSource(
        base,
        'signals',
        'lookback = 100\n',
      ),

      'risk',
      'max_risk = 0.03\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(result.status)
      .toBe('conflict')

    if (result.status === 'conflict') {
      expect(result.nodeConflicts)
        .toHaveLength(2)
    }

    expect(result)
      .not.toHaveProperty('nodes')
  })
})

// ============================================================
// 5. Explicit conflict decisions
// ============================================================

describe('Explicit workspace conflict resolution', () => {
  it('keeps the local file after an explicit decision', () => {
    const base = [
      file(
        'main',
        'main.py',
        'x = 1',
      ),
    ]

    const local = [
      file(
        'main',
        'main.py',
        'x = 2',
      ),
    ]

    const server = [
      file(
        'main',
        'main.py',
        'x = 3',
      ),
    ]

    expect(
      mergeResearchWorkspaces(
        base,
        local,
        server,

        choices([
          ['main', 'local'],
        ]),
      ),
    ).toEqual({
      status: 'merged',
      nodes: local,
    })
  })

  it('keeps the server file after an explicit decision', () => {
    const base = [
      file(
        'main',
        'main.py',
        'x = 1',
      ),
    ]

    const local = [
      file(
        'main',
        'main.py',
        'x = 2',
      ),
    ]

    const server = [
      file(
        'main',
        'main.py',
        'x = 3',
      ),
    ]

    expect(
      mergeResearchWorkspaces(
        base,
        local,
        server,

        choices([
          ['main', 'server'],
        ]),
      ),
    ).toEqual({
      status: 'merged',
      nodes: server,
    })
  })

  it('supports explicitly selecting deletion', () => {
    const result =
      mergeResearchWorkspaces(
        [
          file(
            'main',
            'main.py',
            'x = 1',
          ),
        ],

        [],

        [
          file(
            'main',
            'main.py',
            'x = 2',
          ),
        ],

        choices([
          ['main', 'local'],
        ]),
      )

    expect(result).toEqual({
      status: 'merged',
      nodes: [],
    })
  })

  it('supports explicitly preserving a modified file', () => {
    const modified = [
      file(
        'main',
        'main.py',
        'x = 2',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        [
          file(
            'main',
            'main.py',
            'x = 1',
          ),
        ],

        [],

        modified,

        choices([
          ['main', 'server'],
        ]),
      )

    expect(result).toEqual({
      status: 'merged',
      nodes: modified,
    })
  })

  it('does not discard unrelated automatic changes', () => {
    const base = original()

    const local = changeSource(
      base,
      'signals',
      'lookback = 50\n',
    )

    const server = changeSource(
      changeSource(
        base,
        'signals',
        'lookback = 100\n',
      ),

      'risk',
      'max_risk = 0.02\n',
    )

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,

        choices([
          ['signals', 'local'],
        ]),
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(result.nodes)
        .toContainEqual(
          file(
            'signals',
            'signals.py',
            'lookback = 50\n',
            'src',
          ),
        )

      expect(result.nodes)
        .toContainEqual(
          file(
            'risk',
            'risk.py',
            'max_risk = 0.02\n',
            'src',
          ),
        )
    }
  })

  it('rejects merge choices for unknown node identities', () => {
    expect(() =>
      mergeResearchWorkspaces(
        original(),
        original(),
        original(),

        choices([
          ['missing', 'local'],
        ]),
      ),
    ).toThrow(
      'Merge choice refers to an unknown node',
    )
  })
})

// ============================================================
// 6. Structural merge conflicts
// ============================================================

describe('Workspace structural conflicts', () => {
  it('detects independent additions using the same filename', () => {
    const result =
      mergeResearchWorkspaces(
        [],

        [
          file(
            'local-file',
            'main.py',
          ),
        ],

        [
          file(
            'server-file',
            'main.py',
          ),
        ],
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [],

      structuralConflicts: [
        {
          kind: 'duplicate-name',

          nodeIds: [
            'local-file',
            'server-file',
          ],
        },
      ],
    })
  })

  it('detects case-insensitive filename collisions', () => {
    const result =
      mergeResearchWorkspaces(
        [],

        [
          file(
            'first',
            'main.py',
          ),
        ],

        [
          file(
            'second',
            'MAIN.py',
          ),
        ],
      )

    expect(result).toMatchObject({
      status: 'conflict',

      structuralConflicts: [
        {
          kind: 'duplicate-name',
        },
      ],
    })
  })

  it('detects a file added inside a deleted folder', () => {
    const base = [
      folder('src', 'src'),
    ]

    const local: WorkspaceNode[] = []

    const server = [
      folder('src', 'src'),

      file(
        'main',
        'main.py',
        'print("Research")',
        'src',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [],

      structuralConflicts: [
        {
          kind: 'missing-parent',

          nodeIds: [
            'main',
            'src',
          ],
        },
      ],
    })
  })

  it('detects a parent that became a file', () => {
    const base = [
      folder(
        'src',
        'src',
      ),
    ]

    const local = [
      file(
        'src',
        'src',
        'not a folder',
      ),
    ]

    const server = [
      folder(
        'src',
        'src',
      ),

      file(
        'main',
        'main.py',
        '',
        'src',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(result).toMatchObject({
      status: 'conflict',

      structuralConflicts: [
        {
          kind: 'parent-not-folder',

          nodeIds: [
            'main',
            'src',
          ],
        },
      ],
    })
  })

  it('detects cycles created by independent folder moves', () => {
    const base = [
      folder('a', 'a'),
      folder('b', 'b'),
    ]

    const local = [
      folder('a', 'a', 'b'),
      folder('b', 'b'),
    ]

    const server = [
      folder('a', 'a'),
      folder('b', 'b', 'a'),
    ]

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(result).toMatchObject({
      status: 'conflict',

      nodeConflicts: [],

      structuralConflicts: [
        {
          kind: 'circular-hierarchy',

          nodeIds: [
            'a',
            'b',
          ],
        },
      ],
    })
  })

  it('does not flag identical names in different folders', () => {
    const result =
      mergeResearchWorkspaces(
        [
          folder('a', 'a'),
          folder('b', 'b'),
        ],

        [
          folder('a', 'a'),
          folder('b', 'b'),

          file(
            'first',
            'main.py',
            '',
            'a',
          ),
        ],

        [
          folder('a', 'a'),
          folder('b', 'b'),

          file(
            'second',
            'main.py',
            '',
            'b',
          ),
        ],
      )

    expect(result.status)
      .toBe('merged')
  })

  it('can identify structural conflicts directly', () => {
    const result =
      findWorkspaceStructuralConflicts([
        file(
          'main',
          'main.py',
          '',
          'missing',
        ),
      ])

    expect(result).toMatchObject([
      {
        kind: 'missing-parent',

        nodeIds: [
          'main',
          'missing',
        ],
      },
    ])
  })
})

// ============================================================
// 7. Structural conflict resolution
// ============================================================

describe('Explicit workspace hierarchy resolution', () => {
  it('resolves a missing parent by explicitly retaining the folder', () => {
    const base = [
      folder('src', 'src'),
    ]

    const server = [
      folder('src', 'src'),

      file(
        'main',
        'main.py',
        'print("Research")',
        'src',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        base,
        [],
        server,

        choices([
          ['src', 'server'],
        ]),
      )

    expect(result.status)
      .toBe('merged')

    if (result.status === 'merged') {
      expect(result.nodes)
        .toEqual(
          expect.arrayContaining(server),
        )

      expect(result.nodes)
        .toHaveLength(2)
    }
  })

  it('resolves a duplicate filename by explicitly choosing one addition', () => {
    const local = [
      file(
        'local-file',
        'main.py',
        'local = True',
      ),
    ]

    const server = [
      file(
        'server-file',
        'main.py',
        'server = True',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        [],
        local,
        server,

        choices([
          ['server-file', 'local'],
        ]),
      )

    expect(result).toEqual({
      status: 'merged',
      nodes: local,
    })
  })

  it('resolves independently introduced folder cycles', () => {
    const base = [
      folder('a', 'a'),
      folder('b', 'b'),
    ]

    const local = [
      folder('a', 'a', 'b'),
      folder('b', 'b'),
    ]

    const server = [
      folder('a', 'a'),
      folder('b', 'b', 'a'),
    ]

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,

        choices([
          ['a', 'server'],
        ]),
      )

    expect(result).toEqual({
      status: 'merged',
      nodes: server,
    })
  })

  it('remains blocked if explicit decisions still produce an invalid hierarchy', () => {
    const base = [
      folder('src', 'src'),
    ]

    const server = [
      folder('src', 'src'),

      file(
        'main',
        'main.py',
        '',
        'src',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        base,
        [],
        server,

        choices([
          ['src', 'local'],
        ]),
      )

    expect(result).toMatchObject({
      status: 'conflict',

      structuralConflicts: [
        {
          kind: 'missing-parent',
        },
      ],
    })
  })
})

// ============================================================
// 8. Input validation
// ============================================================

describe('Workspace merge input validation', () => {
  it('rejects invalid base workspaces', () => {
    expect(() =>
      mergeResearchWorkspaces(
        [
          file(
            'orphan',
            'main.py',
            '',
            'missing',
          ),
        ],
        [],
        [],
      ),
    ).toThrow(
      'The base workspace is invalid.',
    )
  })

  it('rejects invalid local workspaces', () => {
    expect(() =>
      mergeResearchWorkspaces(
        [],

        [
          file(
            'main',
            'main.py',
          ),

          file(
            'main',
            'duplicate.py',
          ),
        ],

        [],
      ),
    ).toThrow(
      'The local workspace is invalid.',
    )
  })

  it('rejects invalid server workspaces', () => {
    expect(() =>
      mergeResearchWorkspaces(
        [],
        [],

        [
          folder(
            'src',
            'src',
            'src',
          ),
        ],
      ),
    ).toThrow(
      'The server workspace is invalid.',
    )
  })
})

// ============================================================
// 9. Deterministic output and source preservation
// ============================================================

describe('Workspace merge source preservation', () => {
  it('does not depend on input array order', () => {
    const base = original()

    const local = changeSource(
      base,
      'signals',
      'lookback = 50\n',
    )

    const server = changeSource(
      base,
      'risk',
      'max_risk = 0.02\n',
    )

    expect(
      mergeResearchWorkspaces(
        [...base].reverse(),
        [...local].reverse(),
        [...server].reverse(),
      ),
    ).toEqual(
      mergeResearchWorkspaces(
        base,
        local,
        server,
      ),
    )
  })

  it('does not mutate any input workspace', () => {
    const base = original()

    const local = changeSource(
      base,
      'signals',
      'lookback = 50\n',
    )

    const server = changeSource(
      base,
      'risk',
      'max_risk = 0.02\n',
    )

    const before =
      JSON.stringify({
        base,
        local,
        server,
      })

    mergeResearchWorkspaces(
      base,
      local,
      server,
    )

    expect(
      JSON.stringify({
        base,
        local,
        server,
      }),
    ).toBe(before)
  })

  it('returns independent merged node objects', () => {
    const base = original()

    const result =
      mergeResearchWorkspaces(
        base,
        base,
        base,
      )

    if (result.status !== 'merged') {
      throw new Error(
        'Expected a merged workspace.',
      )
    }

    const main = result.nodes.find(
      (node) => node.id === 'main',
    )

    if (main) {
      main.name = 'changed.py'
    }

    expect(
      base.find(
        (node) => node.id === 'main',
      )?.name,
    ).toBe('main.py')
  })

  it('returns independent conflict snapshots', () => {
    const base = [
      file(
        'main',
        'main.py',
        'x = 1',
      ),
    ]

    const local = [
      file(
        'main',
        'main.py',
        'x = 2',
      ),
    ]

    const server = [
      file(
        'main',
        'main.py',
        'x = 3',
      ),
    ]

    const result =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    if (result.status !== 'conflict') {
      throw new Error(
        'Expected a workspace conflict.',
      )
    }

    const conflict =
      result.nodeConflicts[0]

    if (conflict.local) {
      conflict.local.name =
        'changed.py'
    }

    expect(local[0].name)
      .toBe('main.py')
  })

  it('preserves exact Unicode and source line endings', () => {
    const content =
      '# Analyse financière 📈\r\n'
      + 'print("日本語")\r\n'

    const local = [
      file(
        'main',
        'main.py',
        content,
      ),
    ]

    expect(
      mergeResearchWorkspaces(
        [],
        local,
        [],
      ),
    ).toEqual({
      status: 'merged',

      nodes: local,
    })
  })

  it('produces an identical result when repeated', () => {
    const base = original()

    const local = changeSource(
      base,
      'signals',
      'lookback = 50\n',
    )

    const server = changeSource(
      base,
      'risk',
      'max_risk = 0.02\n',
    )

    const first =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    const second =
      mergeResearchWorkspaces(
        base,
        local,
        server,
      )

    expect(first)
      .toEqual(second)
  })
})
import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  IDBFactory,
} from 'fake-indexeddb'

import {
  createResearchDraftIdentity,
  createResearchDraftRepository,
  validateResearchDraft,
} from '../types/researchDrafts'

import type {
  ResearchDraft,
  ResearchDraftContent,
  ResearchDraftIdentity,
} from '../types/researchDrafts'

import type {
  WorkspaceNode,
} from '../types/workspace'

// ============================================================
// 1. Fixtures
// ============================================================

const OWNER = 'player-1'

const OTHER_OWNER = 'player-2'

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

const DRAFT_ID =
  '44444444-4444-4444-8444-444444444444'

const OTHER_DRAFT_ID =
  '55555555-5555-4555-8555-555555555555'

const TIMESTAMP =
  '2026-12-02T10:00:00.000Z'

function identity(
  overrides: Partial<ResearchDraftIdentity> = {},
): ResearchDraftIdentity {
  return {
    ownerId: OWNER,
    projectId: PROJECT_ID,
    draftId: DRAFT_ID,
    ...overrides,
  }
}

function nodes(
  content = 'lookback = 50\n',
): WorkspaceNode[] {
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
      content,
    },
  ]
}

function content(
  source = 'lookback = 50\n',
): ResearchDraftContent {
  return {
    baseRevisionId: REVISION_ID,
    baseRevisionNumber: 3,
    nodes: nodes(source),
  }
}

function draft(
  overrides: Partial<ResearchDraft> = {},
): ResearchDraft {
  return {
    schemaVersion: 1,

    ...identity(),

    ...content(),

    generation: 1,

    updatedAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function setup() {
  const factory = new IDBFactory()

  const repository =
    createResearchDraftRepository(
      factory,
      () => new Date(TIMESTAMP),
    )

  return {
    factory,
    repository,
  }
}

// ============================================================
// 2. Draft validation
// ============================================================

describe('Research draft validation', () => {
  it('accepts a valid draft', () => {
    expect(
      validateResearchDraft(draft()),
    ).toEqual(draft())
  })

  it('creates independent recovery identifiers', () => {
    const first =
      createResearchDraftIdentity(
        OWNER,
        PROJECT_ID,
      )

    const second =
      createResearchDraftIdentity(
        OWNER,
        PROJECT_ID,
      )

    expect(first.draftId)
      .not.toBe(second.draftId)
  })

  it('rejects unsupported schema versions', () => {
    expect(() =>
      validateResearchDraft({
        ...draft(),
        schemaVersion: 2,
      }),
    ).toThrow()
  })

  it.each([
    0,
    -1,
    1.5,
    NaN,
    Infinity,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects invalid generations %s',
    (generation) => {
      expect(() =>
        validateResearchDraft(
          draft({ generation }),
        ),
      ).toThrow()
    },
  )

  it('rejects missing owners', () => {
    expect(() =>
      validateResearchDraft(
        draft({ ownerId: '' }),
      ),
    ).toThrow()
  })

  it('rejects invalid server project identifiers', () => {
    expect(() =>
      validateResearchDraft(
        draft({
          projectId: 'momentum',
        }),
      ),
    ).toThrow()
  })

  it('rejects invalid draft identifiers', () => {
    expect(() =>
      validateResearchDraft(
        draft({
          draftId: 'invalid',
        }),
      ),
    ).toThrow()
  })

  it('rejects an invalid timestamp', () => {
    expect(() =>
      validateResearchDraft(
        draft({
          updatedAtUtc: 'invalid-date',
        }),
      ),
    ).toThrow()
  })

  it('supports a project without an existing revision', () => {
    const original = draft({
      baseRevisionId: null,
      baseRevisionNumber: 0,
    })

    expect(
      validateResearchDraft(original),
    ).toEqual(original)
  })

  it('rejects a revision number without a revision ID', () => {
    expect(() =>
      validateResearchDraft(
        draft({
          baseRevisionId: null,
          baseRevisionNumber: 3,
        }),
      ),
    ).toThrow()
  })

  it('rejects a revision ID without a revision number', () => {
    expect(() =>
      validateResearchDraft(
        draft({
          baseRevisionId: REVISION_ID,
          baseRevisionNumber: 0,
        }),
      ),
    ).toThrow()
  })

  it('rejects negative revision numbers', () => {
    expect(() =>
      validateResearchDraft(
        draft({
          baseRevisionNumber: -1,
        }),
      ),
    ).toThrow()
  })

  it('rejects orphaned workspace nodes', () => {
    expect(() =>
      validateResearchDraft(
        draft({
          nodes: [
            {
              id: 'orphan',
              parentId: 'missing',
              name: 'main.py',
              kind: 'file',
              content: '',
            },
          ],
        }),
      ),
    ).toThrow()
  })

  it('preserves empty workspaces', () => {
    expect(
      validateResearchDraft(
        draft({ nodes: [] }),
      ).nodes,
    ).toEqual([])
  })

  it('preserves Unicode and source line endings', () => {
    const original = draft({
      nodes: nodes(
        '# Analyse financière 📈\r\nprint("日本語")\r\n',
      ),
    })

    expect(
      validateResearchDraft(original),
    ).toEqual(original)
  })

  it('does not silently normalize unsaved source', () => {
    const original = draft({
      nodes: nodes(
        'text = "cafe\u0301"\n',
      ),
    })

    expect(
      validateResearchDraft(original),
    ).toEqual(original)
  })

  it('preserves source exceeding the server file size limit', () => {
    const largeSource =
      'a'.repeat(2 * 1024 * 1024 + 1)

    const validated =
      validateResearchDraft(
        draft({
          nodes: nodes(largeSource),
        }),
      )

    expect(validated.nodes)
      .toEqual(nodes(largeSource))
  })

  it('returns independent source node objects', () => {
    const original = draft()

    const validated =
      validateResearchDraft(original)

    validated.nodes[0].name = 'modified'

    expect(original.nodes[0].name)
      .toBe('src')
  })

  it('excludes unknown stored properties', () => {
    const validated =
      validateResearchDraft({
        ...draft(),
        unexpected: 'ignored',
      })

    expect(validated)
      .not.toHaveProperty('unexpected')
  })
})

// ============================================================
// 3. IndexedDB storage
// ============================================================

describe('Research draft persistence', () => {
  it('returns null when the draft does not exist', async () => {
    const { repository } = setup()

    await expect(
      repository.get(identity()),
    ).resolves.toBeNull()
  })

  it('returns an empty draft list for a new project', async () => {
    const { repository } = setup()

    await expect(
      repository.list(identity()),
    ).resolves.toEqual([])
  })

  it('creates the first draft generation', async () => {
    const { repository } = setup()

    await expect(
      repository.save(
        identity(),
        content(),
        null,
      ),
    ).resolves.toEqual(draft())
  })

  it('retrieves the committed draft', async () => {
    const { repository } = setup()

    const saved =
      await repository.save(
        identity(),
        content(),
        null,
      )

    await expect(
      repository.get(identity()),
    ).resolves.toEqual(saved)
  })

  it('persists drafts across repository instances', async () => {
    const {
      factory,
      repository,
    } = setup()

    const saved =
      await repository.save(
        identity(),
        content(),
        null,
      )

    const reopened =
      createResearchDraftRepository(
        factory,
      )

    await expect(
      reopened.get(identity()),
    ).resolves.toEqual(saved)
  })

  it('persists oversized source as a recovery draft', async () => {
    const { repository } = setup()

    const largeSource =
      'x'.repeat(2 * 1024 * 1024 + 1)

    await repository.save(
      identity(),
      content(largeSource),
      null,
    )

    const restored =
      await repository.get(identity())

    expect(restored?.nodes)
      .toEqual(nodes(largeSource))
  })

  it('captures source before awaiting IndexedDB', async () => {
    const { repository } = setup()

    const workingCopy = content()

    const saving = repository.save(
      identity(),
      workingCopy,
      null,
    )

    const file = workingCopy.nodes.find(
      (node) => node.kind === 'file',
    )

    if (file?.kind === 'file') {
      file.content =
        'lookback = 100\n'
    }

    const saved = await saving

    expect(saved.nodes)
      .toEqual(nodes())

    expect(saved.nodes)
      .not.toEqual(workingCopy.nodes)
  })

  it('does not modify persistence when a returned draft is edited', async () => {
    const { repository } = setup()

    const saved =
      await repository.save(
        identity(),
        content(),
        null,
      )

    saved.nodes[0].name = 'changed'

    const restored =
      await repository.get(identity())

    expect(restored?.nodes[0].name)
      .toBe('src')
  })
})

// ============================================================
// 4. Draft update concurrency
// ============================================================

describe('Research draft generation concurrency', () => {
  it('increments the draft generation after an update', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    const updated =
      await repository.save(
        identity(),
        content('lookback = 100\n'),
        1,
      )

    expect(updated.generation)
      .toBe(2)

    expect(updated.nodes)
      .toEqual(
        nodes('lookback = 100\n'),
      )
  })

  it('rejects accidental replacement of an existing draft', async () => {
    const { repository } = setup()

    const original =
      await repository.save(
        identity(),
        content(),
        null,
      )

    await expect(
      repository.save(
        identity(),
        content('unexpected change'),
        null,
      ),
    ).rejects.toMatchObject({
      code: 'DRAFT_GENERATION_CONFLICT',
    })

    await expect(
      repository.get(identity()),
    ).resolves.toEqual(original)
  })

  it('rejects an outdated generation', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    const updated =
      await repository.save(
        identity(),
        content('lookback = 100\n'),
        1,
      )

    await expect(
      repository.save(
        identity(),
        content('lookback = 200\n'),
        1,
      ),
    ).rejects.toMatchObject({
      code: 'DRAFT_GENERATION_CONFLICT',
    })

    await expect(
      repository.get(identity()),
    ).resolves.toEqual(updated)
  })

  it('rejects an update to a nonexistent draft', async () => {
    const { repository } = setup()

    await expect(
      repository.save(
        identity(),
        content(),
        1,
      ),
    ).rejects.toMatchObject({
      code: 'DRAFT_GENERATION_CONFLICT',
    })
  })

  it('allows only one concurrent update against the same generation', async () => {
    const {
      factory,
      repository,
    } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    const secondRepository =
      createResearchDraftRepository(
        factory,
      )

    const results =
      await Promise.allSettled([
        repository.save(
          identity(),
          content('lookback = 100\n'),
          1,
        ),

        secondRepository.save(
          identity(),
          content('lookback = 200\n'),
          1,
        ),
      ])

    const successful = results.filter(
      (result) =>
        result.status === 'fulfilled',
    )

    const rejected = results.filter(
      (result) =>
        result.status === 'rejected',
    )

    expect(successful)
      .toHaveLength(1)

    expect(rejected)
      .toHaveLength(1)

    expect(rejected[0].reason)
      .toMatchObject({
        code: 'DRAFT_GENERATION_CONFLICT',
      })

    const persisted =
      await repository.get(identity())

    expect(persisted?.generation)
      .toBe(2)

    expect(persisted?.nodes)
      .toEqual(successful[0].value.nodes)
  })

  it('allows the base revision to advance after a confirmed server save', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    const updated =
      await repository.save(
        identity(),

        {
          ...content(
            'lookback = 100\n',
          ),

          baseRevisionId:
            OTHER_PROJECT_ID,

          baseRevisionNumber: 4,
        },

        1,
      )

    expect(updated.baseRevisionNumber)
      .toBe(4)

    expect(updated.baseRevisionId)
      .toBe(OTHER_PROJECT_ID)

    expect(updated.generation)
      .toBe(2)
  })
})

// ============================================================
// 5. Account and project isolation
// ============================================================

describe('Research draft storage isolation', () => {
  it('isolates drafts belonging to different accounts', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    await expect(
      repository.get(
        identity({
          ownerId: OTHER_OWNER,
        }),
      ),
    ).resolves.toBeNull()

    await expect(
      repository.list(
        identity({
          ownerId: OTHER_OWNER,
        }),
      ),
    ).resolves.toEqual([])
  })

  it('isolates different research projects', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    await expect(
      repository.list(
        identity({
          projectId: OTHER_PROJECT_ID,
        }),
      ),
    ).resolves.toEqual([])
  })

  it('supports multiple independent drafts of one project', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    await repository.save(
      identity({
        draftId: OTHER_DRAFT_ID,
      }),

      content('lookback = 200\n'),

      null,
    )

    const drafts =
      await repository.list(identity())

    expect(drafts)
      .toHaveLength(2)

    expect(
      new Set(
        drafts.map(
          (item) => item.draftId,
        ),
      ),
    ).toEqual(
      new Set([
        DRAFT_ID,
        OTHER_DRAFT_ID,
      ]),
    )
  })

  it('returns the most recently updated draft first', async () => {
    const factory = new IDBFactory()

    const timestamps = [
      '2026-12-02T10:00:00.000Z',
      '2026-12-02T11:00:00.000Z',
    ]

    const repository =
      createResearchDraftRepository(
        factory,

        () => new Date(
          timestamps.shift()!,
        ),
      )

    await repository.save(
      identity(),
      content(),
      null,
    )

    await repository.save(
      identity({
        draftId: OTHER_DRAFT_ID,
      }),
      content(),
      null,
    )

    const drafts =
      await repository.list(identity())

    expect(
      drafts.map(
        (item) => item.draftId,
      ),
    ).toEqual([
      OTHER_DRAFT_ID,
      DRAFT_ID,
    ])
  })

  it('normalizes project and draft GUID casing', async () => {
    const { repository } = setup()

    const original = identity({
      projectId:
        'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa',

      draftId:
        'bbbbbbbb-bbbb-4bbb-8bbb-bbbbbbbbbbbb',
    })

    const saved =
      await repository.save(
        original,
        content(),
        null,
      )

    await expect(
      repository.get({
        ...original,

        projectId:
          original.projectId.toUpperCase(),

        draftId:
          original.draftId.toUpperCase(),
      }),
    ).resolves.toEqual(saved)
  })
})

// ============================================================
// 6. Explicit draft deletion
// ============================================================

describe('Research draft deletion', () => {
  it('removes the observed draft generation', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    await expect(
      repository.remove(
        identity(),
        1,
      ),
    ).resolves.toBe(true)

    await expect(
      repository.get(identity()),
    ).resolves.toBeNull()
  })

  it('returns false when a draft does not exist', async () => {
    const { repository } = setup()

    await expect(
      repository.remove(
        identity(),
        1,
      ),
    ).resolves.toBe(false)
  })

  it('rejects deletion using an outdated generation', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    const updated =
      await repository.save(
        identity(),
        content('lookback = 100\n'),
        1,
      )

    await expect(
      repository.remove(
        identity(),
        1,
      ),
    ).rejects.toMatchObject({
      code: 'DRAFT_GENERATION_CONFLICT',
    })

    await expect(
      repository.get(identity()),
    ).resolves.toEqual(updated)
  })

  it('does not delete other drafts of the same project', async () => {
    const { repository } = setup()

    await repository.save(
      identity(),
      content(),
      null,
    )

    const other =
      identity({
        draftId: OTHER_DRAFT_ID,
      })

    const preserved =
      await repository.save(
        other,
        content(),
        null,
      )

    await repository.remove(
      identity(),
      1,
    )

    await expect(
      repository.get(other),
    ).resolves.toEqual(preserved)
  })

  it('does not delete another account draft', async () => {
    const { repository } = setup()

    const other =
      identity({
        ownerId: OTHER_OWNER,
      })

    const preserved =
      await repository.save(
        other,
        content(),
        null,
      )

    await expect(
      repository.remove(
        identity(),
        1,
      ),
    ).resolves.toBe(false)

    await expect(
      repository.get(other),
    ).resolves.toEqual(preserved)
  })
})
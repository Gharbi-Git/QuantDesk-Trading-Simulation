import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createResearchRevisionCatalog,
  decodeResearchRevisionPage,
  isCurrentResearchRevision,
  REVISION_HISTORY_DEFAULT_LIMIT,
  REVISION_HISTORY_MAX_LIMIT,
} from '../api/researchRevisionCatalog'

import type {
  ResearchRevisionCatalogTransport,
  ResearchRevisionPage,
} from '../api/researchRevisionCatalog'

import type {
  ResearchWorkspaceRevisionResponse,
} from '../api/researchContracts'

import {
  ResearchApiError,
} from '../api/researchApi'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

const TIMESTAMP =
  '2026-12-03T12:00:00Z'

function revisionId(
  revisionNumber: number,
): string {
  return (
    '33333333-3333-4333-8333-'
    + String(revisionNumber)
      .padStart(12, '0')
  )
}

function revision(
  revisionNumber: number,

  overrides:
    Partial<ResearchWorkspaceRevisionResponse> = {},
): ResearchWorkspaceRevisionResponse {
  return {
    id:
      revisionId(revisionNumber),

    projectId:
      PROJECT_ID,

    revisionNumber,

    formatVersion: '1.0',

    archiveDigest:
      `sha256:${'a'.repeat(64)}`,

    compressedSizeBytes: 1024,

    uncompressedSizeBytes: 4096,

    entryCount: 4,

    createdAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function page(
  overrides: Partial<ResearchRevisionPage> = {},
): ResearchRevisionPage {
  return {
    projectId: PROJECT_ID,

    currentRevisionId: revisionId(5),

    currentRevisionNumber: 5,

    items: [
      revision(5),
      revision(4),
      revision(3),
      revision(2),
      revision(1),
    ],

    limit:
      REVISION_HISTORY_DEFAULT_LIMIT,

    nextBeforeRevisionNumber: null,

    hasMore: false,

    ...overrides,
  }
}

function emptyPage(): ResearchRevisionPage {
  return page({
    currentRevisionId: null,

    currentRevisionNumber: 0,

    items: [],
  })
}

function firstPage(): ResearchRevisionPage {
  return page({
    items: [
      revision(5),
      revision(4),
    ],

    limit: 2,

    nextBeforeRevisionNumber: 4,

    hasMore: true,
  })
}

function secondPage(): ResearchRevisionPage {
  return page({
    items: [
      revision(3),
      revision(2),
    ],

    limit: 2,

    nextBeforeRevisionNumber: 2,

    hasMore: true,
  })
}

function finalPage(): ResearchRevisionPage {
  return page({
    items: [
      revision(1),
    ],

    limit: 2,

    nextBeforeRevisionNumber: null,

    hasMore: false,
  })
}

function setup() {
  const api = {
    listRevisions:
      vi.fn<
        ResearchRevisionCatalogTransport[
          'listRevisions'
        ]
      >(),
  }

  api.listRevisions.mockResolvedValue(
    page(),
  )

  const catalog =
    createResearchRevisionCatalog(api)

  return {
    api,

    catalog,
  }
}

// ============================================================
// 2. Valid history responses
// ============================================================

describe('Research revision history decoding', () => {
  it('decodes a valid revision history page', () => {
    const original = page()

    expect(
      decodeResearchRevisionPage(
        original,
        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('accepts a project without committed revisions', () => {
    expect(
      decodeResearchRevisionPage(
        emptyPage(),
        PROJECT_ID,
      ),
    ).toEqual(emptyPage())
  })

  it('preserves descending server ordering', () => {
    const result =
      decodeResearchRevisionPage(
        page(),
        PROJECT_ID,
      )

    expect(
      result.items.map(
        (item) => item.revisionNumber,
      ),
    ).toEqual([
      5,
      4,
      3,
      2,
      1,
    ])
  })

  it('accepts an empty page after the final cursor', () => {
    const result =
      decodeResearchRevisionPage(
        page({
          items: [],
        }),

        PROJECT_ID,

        {
          beforeRevisionNumber: 1,
        },
      )

    expect(result.items)
      .toEqual([])

    expect(result.hasMore)
      .toBe(false)
  })

  it('returns independent metadata objects', () => {
    const original = page()

    const result =
      decodeResearchRevisionPage(
        original,
        PROJECT_ID,
      )

    expect(result)
      .not.toBe(original)

    expect(result.items)
      .not.toBe(original.items)

    expect(result.items[0])
      .not.toBe(original.items[0])

    result.items[0].entryCount = 10

    expect(
      original.items[0].entryCount,
    ).toBe(4)
  })

  it('does not expose fields outside the metadata contract', () => {
    const result =
      decodeResearchRevisionPage(
        {
          ...page(),

          items: [
            {
              ...revision(5),

              content: 'Unexpected source data',

              ownerUserId: 'Unexpected owner',
            },
          ],
        },

        PROJECT_ID,
      )

    expect(result.items[0])
      .not.toHaveProperty('content')

    expect(result.items[0])
      .not.toHaveProperty('ownerUserId')
  })

  it('accepts case-insensitive GUID representations', () => {
    const projectId =
      'aaaaaaaa-aaaa-4aaa-8aaa-aaaaaaaaaaaa'

    const definition = page({
      projectId,

      items: [
        revision(5, {
          projectId:
            projectId.toUpperCase(),
        }),
      ],
    })

    expect(
      decodeResearchRevisionPage(
        definition,
        projectId.toUpperCase(),
      ).projectId,
    ).toBe(projectId)
  })
})

// ============================================================
// 3. Project and revision identity
// ============================================================

describe('Research revision identity validation', () => {
  it.each([
    '',
    'invalid',
    EMPTY_GUID,
  ])(
    'rejects invalid requested project ID %s',
    (projectId) => {
      expect(() =>
        decodeResearchRevisionPage(
          page(),
          projectId,
        ),
      ).toThrow(
        'Invalid research project identifier',
      )
    },
  )

  it('rejects a history page from another project', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          projectId: OTHER_PROJECT_ID,
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'different project',
    )
  })

  it('rejects a revision belonging to another project', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5, {
              projectId: OTHER_PROJECT_ID,
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'different project',
    )
  })

  it('rejects an empty revision GUID', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5, {
              id: EMPTY_GUID,
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid workspace revision identifier',
    )
  })

  it('rejects a duplicate revision identifier', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5),

            revision(4, {
              id: revisionId(5),
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Duplicate workspace revision identifier',
    )
  })

  it('rejects duplicate revision numbers', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5),

            revision(5, {
              id: revisionId(99),
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'ordered newest first',
    )
  })

  it('rejects ascending revision order', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(3),
            revision(4),
            revision(5),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'ordered newest first',
    )
  })

  it('rejects a revision newer than the current revision', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(6),
            revision(5),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'exceeds the current project revision',
    )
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
        decodeResearchRevisionPage(
          page({
            items: [
              revision(5, {
                revisionNumber,
              }),
            ],
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid workspace revision number',
      )
    },
  )
})

// ============================================================
// 4. Current revision consistency
// ============================================================

describe('Current revision consistency', () => {
  it('rejects a missing current revision identifier', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          currentRevisionId: null,
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'current revision identity is inconsistent',
    )
  })

  it('rejects a revision ID when the current number is zero', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          currentRevisionNumber: 0,

          items: [],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'current revision identity is inconsistent',
    )
  })

  it('rejects a mismatched current revision identifier', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          currentRevisionId:
            revisionId(99),
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'current workspace revision does not match',
    )
  })

  it('rejects a missing current revision on the first page', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(4),
            revision(3),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'missing from history',
    )
  })

  it('allows older pages without the current revision', () => {
    expect(
      decodeResearchRevisionPage(
        secondPage(),

        PROJECT_ID,

        {
          limit: 2,

          beforeRevisionNumber: 4,
        },
      ),
    ).toEqual(secondPage())
  })

  it('rejects revision history for a project at revision zero', () => {
    expect(() =>
      decodeResearchRevisionPage(
        {
          ...emptyPage(),

          items: [
            revision(1),
          ],
        },

        PROJECT_ID,
      ),
    ).toThrow(ResearchApiError)
  })
})

// ============================================================
// 5. Archive metadata validation
// ============================================================

describe('Research revision archive metadata', () => {
  it('rejects an unsupported archive format', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5, {
              formatVersion: '2.0',
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Unsupported workspace archive format',
    )
  })

  it.each([
    '',
    'sha256:invalid',
    `sha256:${'z'.repeat(64)}`,
    `sha256:${'a'.repeat(63)}`,
    `md5:${'a'.repeat(32)}`,
  ])(
    'rejects invalid archive digest %s',
    (archiveDigest) => {
      expect(() =>
        decodeResearchRevisionPage(
          page({
            items: [
              revision(5, {
                archiveDigest,
              }),
            ],
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid workspace archive digest',
      )
    },
  )

  it.each([
    0,
    -1,
    1.5,
    8 * 1024 * 1024 + 1,
  ])(
    'rejects invalid compressed size %s',
    (compressedSizeBytes) => {
      expect(() =>
        decodeResearchRevisionPage(
          page({
            items: [
              revision(5, {
                compressedSizeBytes,
              }),
            ],
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid compressed archive size',
      )
    },
  )

  it.each([
    0,
    -1,
    1.5,
    32 * 1024 * 1024 + 1,
  ])(
    'rejects invalid uncompressed size %s',
    (uncompressedSizeBytes) => {
      expect(() =>
        decodeResearchRevisionPage(
          page({
            items: [
              revision(5, {
                uncompressedSizeBytes,
              }),
            ],
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid uncompressed archive size',
      )
    },
  )

  it('rejects an excessive archive compression ratio', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5, {
              compressedSizeBytes: 100,

              uncompressedSizeBytes: 10001,
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid workspace archive compression ratio',
    )
  })

  it('accepts the maximum permitted compression ratio', () => {
    expect(
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5, {
              compressedSizeBytes: 100,

              uncompressedSizeBytes: 10000,
            }),
          ],
        }),

        PROJECT_ID,
      ).items[0].uncompressedSizeBytes,
    ).toBe(10000)
  })

  it.each([
    0,
    -1,
    1.5,
    513,
  ])(
    'rejects invalid archive entry count %s',
    (entryCount) => {
      expect(() =>
        decodeResearchRevisionPage(
          page({
            items: [
              revision(5, {
                entryCount,
              }),
            ],
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid workspace archive entry count',
      )
    },
  )

  it('accepts a manifest-only archive', () => {
    expect(
      decodeResearchRevisionPage(
        page({
          items: [
            revision(5, {
              entryCount: 1,
            }),
          ],
        }),

        PROJECT_ID,
      ).items[0].entryCount,
    ).toBe(1)
  })

  it.each([
    '',
    'not-a-date',
    '2026-12-03',
    '2026-12-03T12:00:00',
    '2026-12-03T12:00:00+01:00',
  ])(
    'rejects invalid or non-UTC timestamp %s',
    (createdAtUtc) => {
      expect(() =>
        decodeResearchRevisionPage(
          page({
            items: [
              revision(5, {
                createdAtUtc,
              }),
            ],
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid workspace revision timestamp',
      )
    },
  )

  it.each([
    '2026-12-03T12:00:00Z',
    '2026-12-03T12:00:00.1234567Z',
    '2026-12-03T12:00:00+00:00',
  ])(
    'accepts backend UTC timestamp %s',
    (createdAtUtc) => {
      expect(
        decodeResearchRevisionPage(
          page({
            items: [
              revision(5, {
                createdAtUtc,
              }),
            ],
          }),

          PROJECT_ID,
        ).items[0].createdAtUtc,
      ).toBe(createdAtUtc)
    },
  )
})

// ============================================================
// 6. Pagination validation
// ============================================================

describe('Research revision history pagination', () => {
  it('accepts a valid first page with a continuation cursor', () => {
    expect(
      decodeResearchRevisionPage(
        firstPage(),

        PROJECT_ID,

        {
          limit: 2,
        },
      ),
    ).toEqual(firstPage())
  })

  it('accepts a valid final page', () => {
    expect(
      decodeResearchRevisionPage(
        finalPage(),

        PROJECT_ID,

        {
          limit: 2,

          beforeRevisionNumber: 2,
        },
      ),
    ).toEqual(finalPage())
  })

  it('rejects a response with an unexpected limit', () => {
    expect(() =>
      decodeResearchRevisionPage(
        firstPage(),

        PROJECT_ID,

        {
          limit: 10,
        },
      ),
    ).toThrow(
      'page limit is inconsistent',
    )
  })

  it('rejects a response containing too many items', () => {
    expect(() =>
      decodeResearchRevisionPage(
        page({
          limit: 2,
        }),

        PROJECT_ID,

        {
          limit: 2,
        },
      ),
    ).toThrow(
      'Invalid revision history item collection',
    )
  })

  it('rejects an inclusive pagination cursor', () => {
    expect(() =>
      decodeResearchRevisionPage(
        firstPage(),

        PROJECT_ID,

        {
          limit: 2,

          beforeRevisionNumber: 5,
        },
      ),
    ).toThrow(
      'exclusive pagination cursor',
    )
  })

  it('rejects a missing continuation cursor', () => {
    expect(() =>
      decodeResearchRevisionPage(
        firstPageWith({
          nextBeforeRevisionNumber: null,
        }),

        PROJECT_ID,

        {
          limit: 2,
        },
      ),
    ).toThrow(
      'cursor and pagination state are inconsistent',
    )
  })

  it('rejects a cursor when hasMore is false', () => {
    expect(() =>
      decodeResearchRevisionPage(
        firstPageWith({
          hasMore: false,
        }),

        PROJECT_ID,

        {
          limit: 2,
        },
      ),
    ).toThrow(
      'cursor and pagination state are inconsistent',
    )
  })

  it('rejects a cursor different from the final revision', () => {
    expect(() =>
      decodeResearchRevisionPage(
        firstPageWith({
          nextBeforeRevisionNumber: 3,
        }),

        PROJECT_ID,

        {
          limit: 2,
        },
      ),
    ).toThrow(
      'Invalid next-page revision boundary',
    )
  })

  it('rejects a partial page claiming more results', () => {
    expect(() =>
      decodeResearchRevisionPage(
        firstPageWith({
          items: [
            revision(5),
          ],

          nextBeforeRevisionNumber: 5,
        }),

        PROJECT_ID,

        {
          limit: 2,
        },
      ),
    ).toThrow(
      'Invalid next-page revision boundary',
    )
  })

  it('rejects a continuation cursor after revision one', () => {
    expect(() =>
      decodeResearchRevisionPage(
        finalPageWith({
          limit: 1,

          nextBeforeRevisionNumber: 1,

          hasMore: true,
        }),

        PROJECT_ID,

        {
          limit: 1,

          beforeRevisionNumber: 2,
        },
      ),
    ).toThrow(
      'Invalid next-page revision boundary',
    )
  })

  it('accepts an advanced server head on an older page', () => {
    const response =
      page({
        currentRevisionId:
          revisionId(6),

        currentRevisionNumber: 6,

        items: [
          revision(3),
          revision(2),
        ],

        limit: 2,

        nextBeforeRevisionNumber: 2,

        hasMore: true,
      })

    const result =
      decodeResearchRevisionPage(
        response,

        PROJECT_ID,

        {
          limit: 2,

          beforeRevisionNumber: 4,
        },
      )

    expect(result.currentRevisionNumber)
      .toBe(6)

    expect(
      result.items.map(
        (item) => item.revisionNumber,
      ),
    ).toEqual([3, 2])
  })
})

function firstPageWith(
  overrides: Partial<ResearchRevisionPage>,
): ResearchRevisionPage {
  return {
    ...firstPage(),

    ...overrides,
  }
}

function finalPageWith(
  overrides: Partial<ResearchRevisionPage>,
): ResearchRevisionPage {
  return {
    ...finalPage(),

    ...overrides,
  }
}

// ============================================================
// 7. Malformed response envelopes
// ============================================================

describe('Malformed revision history responses', () => {
  it.each([
    null,
    [],
    {},
    'invalid response',
  ])(
    'rejects a malformed response envelope',
    (value) => {
      expect(() =>
        decodeResearchRevisionPage(
          value,
          PROJECT_ID,
        ),
      ).toThrow(ResearchApiError)
    },
  )

  it('rejects a non-array item collection', () => {
    expect(() =>
      decodeResearchRevisionPage(
        {
          ...page(),

          items: {},
        },

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid revision history item collection',
    )
  })

  it('rejects a non-boolean pagination flag', () => {
    expect(() =>
      decodeResearchRevisionPage(
        {
          ...page(),

          hasMore: 'false',
        },

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid revision history pagination state',
    )
  })

  it('rejects malformed revision objects', () => {
    expect(() =>
      decodeResearchRevisionPage(
        {
          ...page(),

          items: [null],
        },

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid workspace revision metadata',
    )
  })
})

// ============================================================
// 8. Current revision presentation
// ============================================================

describe('Current research revision detection', () => {
  it('identifies the current committed revision', () => {
    expect(
      isCurrentResearchRevision(
        page(),

        revision(5),
      ),
    ).toBe(true)
  })

  it('does not identify historical revisions as current', () => {
    expect(
      isCurrentResearchRevision(
        page(),

        revision(4),
      ),
    ).toBe(false)
  })

  it('requires matching project identity', () => {
    expect(
      isCurrentResearchRevision(
        page(),

        revision(5, {
          projectId: OTHER_PROJECT_ID,
        }),
      ),
    ).toBe(false)
  })

  it('requires matching revision identity', () => {
    expect(
      isCurrentResearchRevision(
        page(),

        revision(5, {
          id: revisionId(99),
        }),
      ),
    ).toBe(false)
  })

  it('returns false for projects without revisions', () => {
    expect(
      isCurrentResearchRevision(
        emptyPage(),

        revision(1),
      ),
    ).toBe(false)
  })
})

// ============================================================
// 9. HTTP transport
// ============================================================

describe('Research revision catalog HTTP adapter', () => {
  it('uses the backend default page size', async () => {
    const {
      api,
      catalog,
    } = setup()

    const signal =
      new AbortController().signal

    const result =
      await catalog.listPage(
        PROJECT_ID,

        {},

        signal,
      )

    expect(api.listRevisions)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        {
          limit: 50,
        },

        signal,
      )

    expect(result)
      .toEqual(page())
  })

  it('supports the maximum page size', async () => {
    const {
      api,
      catalog,
    } = setup()

    api.listRevisions.mockResolvedValueOnce(
      page({
        limit: REVISION_HISTORY_MAX_LIMIT,
      }),
    )

    await catalog.listPage(
      PROJECT_ID,

      {
        limit: REVISION_HISTORY_MAX_LIMIT,
      },
    )

    expect(api.listRevisions)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        {
          limit: 100,
        },

        undefined,
      )
  })

  it.each([
    0,
    -1,
    101,
    1.5,
    Number.NaN,
    Number.POSITIVE_INFINITY,
  ])(
    'rejects invalid requested page size %s before HTTP',
    async (limit) => {
      const {
        api,
        catalog,
      } = setup()

      await expect(
        catalog.listPage(
          PROJECT_ID,

          {
            limit,
          },
        ),
      ).rejects.toMatchObject({
        code:
          'INVALID_REVISION_HISTORY_REQUEST',
      })

      expect(api.listRevisions)
        .not.toHaveBeenCalled()
    },
  )

  it.each([
    0,
    -1,
    1.5,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects invalid requested cursor %s before HTTP',
    async (beforeRevisionNumber) => {
      const {
        api,
        catalog,
      } = setup()

      await expect(
        catalog.listPage(
          PROJECT_ID,

          {
            beforeRevisionNumber,
          },
        ),
      ).rejects.toMatchObject({
        code:
          'INVALID_REVISION_HISTORY_REQUEST',
      })

      expect(api.listRevisions)
        .not.toHaveBeenCalled()
    },
  )

  it('does not send an invalid project identifier', async () => {
    const {
      api,
      catalog,
    } = setup()

    await expect(
      catalog.listPage('invalid'),
    ).rejects.toMatchObject({
      code:
        'INVALID_REVISION_HISTORY_REQUEST',
    })

    expect(api.listRevisions)
      .not.toHaveBeenCalled()
  })

  it('retrieves the next page using the exclusive cursor', async () => {
    const {
      api,
      catalog,
    } = setup()

    api.listRevisions.mockResolvedValueOnce(
      secondPage(),
    )

    const signal =
      new AbortController().signal

    const result =
      await catalog.listNext(
        firstPage(),

        signal,
      )

    expect(api.listRevisions)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        {
          limit: 2,

          beforeRevisionNumber: 4,
        },

        signal,
      )

    expect(result)
      .toEqual(secondPage())
  })

  it('loads successive pages without repeating revisions', async () => {
    const {
      api,
      catalog,
    } = setup()

    api.listRevisions
      .mockResolvedValueOnce(
        firstPage(),
      )
      .mockResolvedValueOnce(
        secondPage(),
      )
      .mockResolvedValueOnce(
        finalPage(),
      )

    const first =
      await catalog.listPage(
        PROJECT_ID,

        {
          limit: 2,
        },
      )

    const second =
      await catalog.listNext(first)

    expect(second)
      .not.toBeNull()

    if (!second) {
      throw new Error(
        'Expected second revision page.',
      )
    }

    const last =
      await catalog.listNext(second)

    expect(last)
      .not.toBeNull()

    if (!last) {
      throw new Error(
        'Expected final revision page.',
      )
    }

    expect([
      ...first.items,
      ...second.items,
      ...last.items,
    ].map(
      (item) => item.revisionNumber,
    )).toEqual([
      5,
      4,
      3,
      2,
      1,
    ])

    expect(
      await catalog.listNext(last),
    ).toBeNull()

    expect(api.listRevisions)
      .toHaveBeenCalledTimes(3)
  })

  it('does not request another page after the final page', async () => {
    const {
      api,
      catalog,
    } = setup()

    expect(
      await catalog.listNext(
        finalPage(),
      ),
    ).toBeNull()

    expect(api.listRevisions)
      .not.toHaveBeenCalled()
  })

  it('rejects an invalid continuation cursor', async () => {
    const {
      api,
      catalog,
    } = setup()

    await expect(
      catalog.listNext(
        firstPageWith({
          nextBeforeRevisionNumber: null,
        }),
      ),
    ).rejects.toMatchObject({
      code:
        'INVALID_REVISION_HISTORY_REQUEST',
    })

    expect(api.listRevisions)
      .not.toHaveBeenCalled()
  })

  it('preserves project not-found errors', async () => {
    const {
      api,
      catalog,
    } = setup()

    const error = new ResearchApiError(
      404,

      'PROJECT_NOT_FOUND',

      'The research project was not found.',
    )

    api.listRevisions.mockRejectedValueOnce(
      error,
    )

    await expect(
      catalog.listPage(PROJECT_ID),
    ).rejects.toBe(error)
  })

  it('preserves authorization errors', async () => {
    const {
      api,
      catalog,
    } = setup()

    const error = new ResearchApiError(
      403,

      'FORBIDDEN',

      'Access denied.',
    )

    api.listRevisions.mockRejectedValueOnce(
      error,
    )

    await expect(
      catalog.listPage(PROJECT_ID),
    ).rejects.toBe(error)
  })

  it('does not automatically retry a failed HTTP request', async () => {
    const {
      api,
      catalog,
    } = setup()

    api.listRevisions.mockRejectedValueOnce(
      new Error('Network unavailable'),
    )

    await expect(
      catalog.listPage(PROJECT_ID),
    ).rejects.toThrow(
      'Network unavailable',
    )

    expect(api.listRevisions)
      .toHaveBeenCalledTimes(1)
  })
})

// ============================================================
// 10. Request cancellation
// ============================================================

describe('Research revision history cancellation', () => {
  it('does not request an already cancelled page', async () => {
    const {
      api,
      catalog,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      catalog.listPage(
        PROJECT_ID,

        {},

        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.listRevisions)
      .not.toHaveBeenCalled()
  })

  it('does not load another page after cancellation', async () => {
    const {
      api,
      catalog,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      catalog.listNext(
        firstPage(),

        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.listRevisions)
      .not.toHaveBeenCalled()
  })

  it('ignores a response arriving after cancellation', async () => {
    const {
      api,
      catalog,
    } = setup()

    const controller =
      new AbortController()

    api.listRevisions.mockImplementationOnce(
      async () => {
        controller.abort()

        return page()
      },
    )

    await expect(
      catalog.listPage(
        PROJECT_ID,

        {},

        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })
  })
})
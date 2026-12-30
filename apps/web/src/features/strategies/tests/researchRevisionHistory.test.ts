import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createResearchRevisionHistory,
} from '../hooks/useResearchRevisionHistory'

import type {
  HistoricalSnapshot,
  RevisionHistoryCatalog,
  RevisionHistoryReader,
} from '../hooks/useResearchRevisionHistory'

import type {
  ResearchRevisionPage,
} from '../api/researchRevisionCatalog'

import type {
  ResearchWorkspaceRevisionResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Test fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const TIMESTAMP =
  '2026-12-03T12:00:00Z'

function revisionId(
  number: number,
): string {
  return (
    '33333333-3333-4333-8333-'
    + String(number).padStart(12, '0')
  )
}

function revision(
  number: number,
): ResearchWorkspaceRevisionResponse {
  return {
    id: revisionId(number),

    projectId: PROJECT_ID,

    revisionNumber: number,

    formatVersion: '1.0',

    archiveDigest:
      `sha256:${'a'.repeat(64)}`,

    compressedSizeBytes: 1024,

    uncompressedSizeBytes: 4096,

    entryCount: 2,

    createdAtUtc: TIMESTAMP,
  }
}

function page(
  numbers: number[],

  overrides:
    Partial<ResearchRevisionPage> = {},
): ResearchRevisionPage {
  return {
    projectId: PROJECT_ID,

    currentRevisionId:
      revisionId(5),

    currentRevisionNumber: 5,

    items:
      numbers.map(revision),

    limit: 2,

    nextBeforeRevisionNumber: null,

    hasMore: false,

    ...overrides,
  }
}

function firstPage(): ResearchRevisionPage {
  return page(
    [5, 4],
    {
      hasMore: true,

      nextBeforeRevisionNumber: 4,
    },
  )
}

function secondPage(): ResearchRevisionPage {
  return page(
    [3, 2],
    {
      hasMore: true,

      nextBeforeRevisionNumber: 2,
    },
  )
}

function snapshot(
  number: number,
): HistoricalSnapshot {
  return {
    revision: revision(number),

    nodes: [
      {
        id: 'signals',

        parentId: null,

        kind: 'file',

        name: 'signals.py',

        content:
          `lookback = ${number * 10}\n`,
      },
    ],
  }
}

function deferred<T>() {
  let resolve!: (value: T) => void

  let reject!: (error: unknown) => void

  const promise =
    new Promise<T>((accept, decline) => {
      resolve = accept

      reject = decline
    })

  return {
    promise,

    resolve,

    reject,
  }
}

function setup() {
  const catalog = {
    listPage:
      vi.fn<
        RevisionHistoryCatalog['listPage']
      >(),

    listNext:
      vi.fn<
        RevisionHistoryCatalog['listNext']
      >(),
  }

  const reader = {
    loadRevision:
      vi.fn<
        RevisionHistoryReader['loadRevision']
      >(),
  }

  catalog.listPage.mockResolvedValue(
    firstPage(),
  )

  catalog.listNext.mockResolvedValue(
    secondPage(),
  )

  reader.loadRevision.mockResolvedValue(
    snapshot(5),
  )

  const controller =
    createResearchRevisionHistory(
      PROJECT_ID,

      catalog,

      reader,

      2,
    )

  return {
    catalog,

    reader,

    controller,
  }
}

// ============================================================
// 2. Initial revision history
// ============================================================

describe('Research revision history controller', () => {
  it('starts without historical source', () => {
    const {
      controller,
    } = setup()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      page: null,

      revisions: [],

      loading: false,

      selectedRevision: null,

      detail: null,
    })
  })

  it('loads revision metadata without historical source', async () => {
    const {
      controller,

      catalog,

      reader,
    } = setup()

    expect(
      await controller.refresh(),
    ).toBe(true)

    expect(catalog.listPage)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        {
          limit: 2,
        },

        expect.any(AbortSignal),
      )

    expect(
      controller.getSnapshot()
        .revisions
        .map((item) => item.revisionNumber),
    ).toEqual([5, 4])

    expect(reader.loadRevision)
      .not.toHaveBeenCalled()
  })

  it('publishes observable loading and ready states', async () => {
    const {
      controller,
    } = setup()

    const listener =
      vi.fn()

    const unsubscribe =
      controller.subscribe(listener)

    const pending =
      controller.refresh()

    expect(
      controller.getSnapshot().loading,
    ).toBe(true)

    await pending

    expect(
      controller.getSnapshot().loading,
    ).toBe(false)

    expect(listener)
      .toHaveBeenCalled()

    unsubscribe()
  })

  it('accepts an empty revision history', async () => {
    const {
      controller,

      catalog,
    } = setup()

    catalog.listPage.mockResolvedValueOnce(
      page(
        [],
        {
          currentRevisionId: null,

          currentRevisionNumber: 0,
        },
      ),
    )

    expect(
      await controller.refresh(),
    ).toBe(true)

    expect(
      controller.getSnapshot().revisions,
    ).toEqual([])
  })

  it('preserves a first-page loading error', async () => {
    const {
      controller,

      catalog,
    } = setup()

    catalog.listPage.mockRejectedValueOnce(
      new Error('Network unavailable'),
    )

    expect(
      await controller.refresh(),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      loading: false,

      error: 'Network unavailable',

      revisions: [],
    })
  })

  it('can refresh after a failed request', async () => {
    const {
      controller,

      catalog,
    } = setup()

    catalog.listPage.mockRejectedValueOnce(
      new Error('Network unavailable'),
    )

    await controller.refresh()

    expect(
      await controller.refresh(),
    ).toBe(true)

    expect(
      controller.getSnapshot().error,
    ).toBeNull()
  })
})

// ============================================================
// 3. Revision pagination
// ============================================================

describe('Research revision history pagination', () => {
  it('appends older pages in descending order', async () => {
    const {
      controller,

      catalog,
    } = setup()

    await controller.refresh()

    expect(
      await controller.loadMore(),
    ).toBe(true)

    expect(
      controller.getSnapshot()
        .revisions
        .map((item) => item.revisionNumber),
    ).toEqual([5, 4, 3, 2])

    expect(catalog.listNext)
      .toHaveBeenCalledTimes(1)
  })

  it('does not request another page after the last page', async () => {
    const {
      controller,

      catalog,
    } = setup()

    catalog.listPage.mockResolvedValueOnce(
      page([5, 4]),
    )

    await controller.refresh()

    expect(
      await controller.loadMore(),
    ).toBe(false)

    expect(catalog.listNext)
      .not.toHaveBeenCalled()
  })

  it('preserves loaded history after pagination fails', async () => {
    const {
      controller,

      catalog,
    } = setup()

    await controller.refresh()

    catalog.listNext.mockRejectedValueOnce(
      new Error('Page unavailable'),
    )

    expect(
      await controller.loadMore(),
    ).toBe(false)

    expect(
      controller.getSnapshot()
        .revisions
        .map((item) => item.revisionNumber),
    ).toEqual([5, 4])

    expect(
      controller.getSnapshot().error,
    ).toBe('Page unavailable')
  })

  it('rejects duplicated revisions across pages', async () => {
    const {
      controller,

      catalog,
    } = setup()

    await controller.refresh()

    catalog.listNext.mockResolvedValueOnce(
      page([4, 3]),
    )

    expect(
      await controller.loadMore(),
    ).toBe(false)

    expect(
      controller.getSnapshot().revisions,
    ).toHaveLength(2)
  })

  it('prevents duplicate concurrent pagination requests', async () => {
    const {
      controller,

      catalog,
    } = setup()

    await controller.refresh()

    const pending =
      deferred<ResearchRevisionPage>()

    catalog.listNext.mockReturnValueOnce(
      pending.promise,
    )

    const first =
      controller.loadMore()

    expect(
      await controller.loadMore(),
    ).toBe(false)

    pending.resolve(
      secondPage(),
    )

    expect(await first)
      .toBe(true)

    expect(catalog.listNext)
      .toHaveBeenCalledTimes(1)
  })

  it('requires refresh when the current revision changes', async () => {
    const {
      controller,

      catalog,
    } = setup()

    await controller.refresh()

    catalog.listNext.mockResolvedValueOnce(
      page(
        [3, 2],
        {
          currentRevisionId:
            revisionId(6),

          currentRevisionNumber: 6,
        },
      ),
    )

    expect(
      await controller.loadMore(),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      headChanged: true,

      loading: false,
    })

    expect(
      controller.getSnapshot().revisions,
    ).toHaveLength(2)

    expect(
      await controller.loadMore(),
    ).toBe(false)
  })

  it('clears the changed-head warning after refresh', async () => {
    const {
      controller,

      catalog,
    } = setup()

    await controller.refresh()

    catalog.listNext.mockResolvedValueOnce(
      page(
        [3, 2],
        {
          currentRevisionId:
            revisionId(6),

          currentRevisionNumber: 6,
        },
      ),
    )

    await controller.loadMore()

    catalog.listPage.mockResolvedValueOnce(
      page(
        [6, 5],
        {
          currentRevisionId:
            revisionId(6),

          currentRevisionNumber: 6,
        },
      ),
    )

    expect(
      await controller.refresh(),
    ).toBe(true)

    expect(
      controller.getSnapshot().headChanged,
    ).toBe(false)

    expect(
      controller.getSnapshot()
        .revisions[0].revisionNumber,
    ).toBe(6)
  })
})

// ============================================================
// 4. Historical source inspection
// ============================================================

describe('Historical workspace inspection', () => {
  it('loads source only for the selected revision', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    expect(
      await controller.inspect(
        revisionId(5),
      ),
    ).toBe(true)

    expect(reader.loadRevision)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        revisionId(5),

        expect.any(AbortSignal),
      )

    expect(
      controller.getSnapshot().detail,
    ).toEqual(snapshot(5))
  })

  it('does not request an unknown revision', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    expect(
      await controller.inspect(
        revisionId(99),
      ),
    ).toBe(false)

    expect(reader.loadRevision)
      .not.toHaveBeenCalled()
  })

  it('rejects a different historical revision', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    reader.loadRevision.mockResolvedValueOnce(
      snapshot(4),
    )

    expect(
      await controller.inspect(
        revisionId(5),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().detail,
    ).toBeNull()

    expect(
      controller.getSnapshot().detailError,
    ).toContain(
      'does not match',
    )
  })

  it('rejects source belonging to another project', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    const response = snapshot(5)

    response.revision.projectId =
      OTHER_PROJECT_ID

    reader.loadRevision.mockResolvedValueOnce(
      response,
    )

    expect(
      await controller.inspect(
        revisionId(5),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot().detail,
    ).toBeNull()
  })

  it('rejects changed immutable archive metadata', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    const response =
      snapshot(5)

    response.revision.archiveDigest =
      `sha256:${'b'.repeat(64)}`

    reader.loadRevision.mockResolvedValueOnce(
      response,
    )

    expect(
      await controller.inspect(
        revisionId(5),
      ),
    ).toBe(false)
  })

  it('retains the revision list when source retrieval fails', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    reader.loadRevision.mockRejectedValueOnce(
      new Error(
        'Historical source unavailable',
      ),
    )

    expect(
      await controller.inspect(
        revisionId(5),
      ),
    ).toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      detail: null,

      detailLoading: false,

      detailError:
        'Historical source unavailable',
    })

    expect(
      controller.getSnapshot().revisions,
    ).toHaveLength(2)
  })

  it('clears the selected historical source', async () => {
    const {
      controller,
    } = setup()

    await controller.refresh()

    await controller.inspect(
      revisionId(5),
    )

    controller.clearSelection()

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      detail: null,

      selectedRevision: null,

      detailLoading: false,

      detailError: null,
    })
  })

  it('stores independent historical node objects', async () => {
    const {
      controller,

      reader,
    } = setup()

    const original =
      snapshot(5)

    reader.loadRevision.mockResolvedValueOnce(
      original,
    )

    await controller.refresh()

    await controller.inspect(
      revisionId(5),
    )

    expect(
      controller.getSnapshot().detail,
    ).not.toBe(original)

    expect(
      controller.getSnapshot().detail?.nodes[0],
    ).not.toBe(original.nodes[0])
  })
})

// ============================================================
// 5. Cancellation and stale response protection
// ============================================================

describe('Revision history request lifecycle', () => {
  it('ignores an older source request after another selection', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    const first =
      deferred<HistoricalSnapshot>()

    reader.loadRevision
      .mockReturnValueOnce(
        first.promise,
      )
      .mockResolvedValueOnce(
        snapshot(4),
      )

    const pending =
      controller.inspect(
        revisionId(5),
      )

    expect(
      await controller.inspect(
        revisionId(4),
      ),
    ).toBe(true)

    first.resolve(
      snapshot(5),
    )

    expect(await pending)
      .toBe(false)

    expect(
      controller.getSnapshot()
        .detail?.revision.revisionNumber,
    ).toBe(4)
  })

  it('ignores historical source arriving after cancellation', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    const pending =
      deferred<HistoricalSnapshot>()

    reader.loadRevision.mockReturnValueOnce(
      pending.promise,
    )

    const operation =
      controller.inspect(
        revisionId(5),
      )

    controller.cancel()

    pending.resolve(
      snapshot(5),
    )

    expect(await operation)
      .toBe(false)

    expect(
      controller.getSnapshot().detail,
    ).toBeNull()
  })

  it('ignores a history response superseded by refresh', async () => {
    const {
      controller,

      catalog,
    } = setup()

    const first =
      deferred<ResearchRevisionPage>()

    catalog.listPage
      .mockReturnValueOnce(
        first.promise,
      )
      .mockResolvedValueOnce(
        page(
          [6, 5],
          {
            currentRevisionId:
              revisionId(6),

            currentRevisionNumber: 6,
          },
        ),
      )

    const pending =
      controller.refresh()

    expect(
      await controller.refresh(),
    ).toBe(true)

    first.resolve(
      firstPage(),
    )

    expect(await pending)
      .toBe(false)

    expect(
      controller.getSnapshot()
        .revisions[0].revisionNumber,
    ).toBe(6)
  })

  it('cancels pending source retrieval when history is refreshed', async () => {
    const {
      controller,

      reader,
    } = setup()

    await controller.refresh()

    const pending =
      deferred<HistoricalSnapshot>()

    reader.loadRevision.mockReturnValueOnce(
      pending.promise,
    )

    const operation =
      controller.inspect(
        revisionId(5),
      )

    await controller.refresh()

    pending.resolve(
      snapshot(5),
    )

    expect(await operation)
      .toBe(false)

    expect(
      controller.getSnapshot(),
    ).toMatchObject({
      selectedRevision: null,

      detail: null,

      detailLoading: false,
    })
  })
})
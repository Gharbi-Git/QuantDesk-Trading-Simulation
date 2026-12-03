import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  canAddDatasetAttachment,
  createResearchDatasetAttachmentCatalog,
  decodeDatasetAttachment,
  decodeDatasetAttachmentList,
  findDatasetAttachment,
  getDatasetLogicalFileName,
  isDatasetAlias,
  isDatasetAliasAvailable,
  isDatasetIdentifier,
  isDatasetVersion,
  validateDatasetAttachmentDraft,
  DATASET_ATTACHMENT_LIMIT,
} from '../api/researchDatasetAttachmentCatalog'

import type {
  DatasetAttachment,
  DatasetAttachmentDraft,
  DatasetAttachmentList,
  ResearchDatasetAttachmentTransport,
} from '../api/researchDatasetAttachmentCatalog'

import {
  ResearchApiError,
} from '../api/researchApi'

// ============================================================
// 1. Fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const OTHER_PROJECT_ID =
  '22222222-2222-4222-8222-222222222222'

const ATTACHMENT_ID =
  '33333333-3333-4333-8333-333333333333'

const OTHER_ATTACHMENT_ID =
  '44444444-4444-4444-8444-444444444444'

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

const TIMESTAMP =
  '2026-12-03T12:00:00Z'

function draft(
  overrides:
    Partial<DatasetAttachmentDraft> = {},
): DatasetAttachmentDraft {
  return {
    datasetId: 'equities.us.daily',

    datasetVersion: '2026-12-01',

    alias: 'us_equities',

    format: 'csv',

    ...overrides,
  }
}

function attachment(
  overrides:
    Partial<DatasetAttachment> = {},
): DatasetAttachment {
  return {
    id: ATTACHMENT_ID,

    projectId: PROJECT_ID,

    ...draft(),

    logicalFileName: 'us_equities.csv',

    createdAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function catalog(
  overrides:
    Partial<DatasetAttachmentList> = {},
): DatasetAttachmentList {
  return {
    projectId: PROJECT_ID,

    items: [
      attachment(),
    ],

    ...overrides,
  }
}

function fullCatalog(): DatasetAttachmentList {
  return catalog({
    items: Array.from(
      {
        length: DATASET_ATTACHMENT_LIMIT,
      },

      (_, index) =>
        attachment({
          id:
            '77777777-7777-4777-8777-'
            + String(index + 1)
              .padStart(12, '0'),

          alias: `dataset_${index}`,

          logicalFileName:
            `dataset_${index}.csv`,
        }),
    ),
  })
}

function setup() {
  const api = {
    listDatasetAttachments:
      vi.fn<
        ResearchDatasetAttachmentTransport[
          'listDatasetAttachments'
        ]
      >(),

    getDatasetAttachment:
      vi.fn<
        ResearchDatasetAttachmentTransport[
          'getDatasetAttachment'
        ]
      >(),

    createDatasetAttachment:
      vi.fn<
        ResearchDatasetAttachmentTransport[
          'createDatasetAttachment'
        ]
      >(),

    deleteDatasetAttachment:
      vi.fn<
        ResearchDatasetAttachmentTransport[
          'deleteDatasetAttachment'
        ]
      >(),
  }

  api.listDatasetAttachments.mockResolvedValue(
    catalog(),
  )

  api.getDatasetAttachment.mockResolvedValue(
    attachment(),
  )

  api.createDatasetAttachment.mockResolvedValue(
    attachment(),
  )

  api.deleteDatasetAttachment.mockResolvedValue(
    undefined,
  )

  const adapter =
    createResearchDatasetAttachmentCatalog(
      api,
    )

  return {
    api,

    adapter,
  }
}

// ============================================================
// 2. Dataset identifier validation
// ============================================================

describe('Dataset identifier validation', () => {
  it.each([
    'equities.us.daily',
    'NASDAQ:AAPL',
    'dataset_001',
    'version-1.0',
    'a'.repeat(128),
  ])(
    'accepts identifier %s',
    (value) => {
      expect(
        isDatasetIdentifier(value),
      ).toBe(true)
    },
  )

  it.each([
    '',
    ' ',
    'dataset/file',
    'dataset\\file',
    'dataset name',
    ' dataset',
    'dataset ',
    'dataset\n',
    'dataset\r',
    'données',
    'a'.repeat(129),
  ])(
    'rejects invalid identifier %s',
    (value) => {
      expect(
        isDatasetIdentifier(value),
      ).toBe(false)
    },
  )

  it('rejects the mutable latest version', () => {
    expect(
      isDatasetVersion('latest'),
    ).toBe(false)
  })

  it('accepts an explicit immutable version', () => {
    expect(
      isDatasetVersion('2026-12-01'),
    ).toBe(true)
  })

  it('preserves case-sensitive backend version semantics', () => {
    expect(
      isDatasetVersion('LATEST'),
    ).toBe(true)
  })
})

// ============================================================
// 3. Alias and format validation
// ============================================================

describe('Dataset aliases and formats', () => {
  it.each([
    'a',
    'prices',
    'us_equities',
    'market_2026',
    'a'.repeat(64),
  ])(
    'accepts alias %s',
    (alias) => {
      expect(
        isDatasetAlias(alias),
      ).toBe(true)
    },
  )

  it.each([
    '',
    'AAPL',
    '1dataset',
    '_dataset',
    'daily-prices',
    'daily.prices',
    'daily prices',
    '../prices',
    'prices/',
    'prices\n',
    'prices ',
    'échantillon',
    'a'.repeat(65),
  ])(
    'rejects invalid alias %s',
    (alias) => {
      expect(
        isDatasetAlias(alias),
      ).toBe(false)
    },
  )

  it('derives the CSV logical filename', () => {
    expect(
      getDatasetLogicalFileName(
        'prices',
        'csv',
      ),
    ).toBe('prices.csv')
  })

  it('derives the Parquet logical filename', () => {
    expect(
      getDatasetLogicalFileName(
        'prices',
        'parquet',
      ),
    ).toBe('prices.parquet')
  })

  it('does not allow REST as a dataset format', () => {
    expect(() =>
      validateDatasetAttachmentDraft({
        ...draft(),

        format: 'rest',
      }),
    ).toThrow(
      'Dataset format must be csv or parquet',
    )
  })

  it('does not allow GraphQL as a dataset format', () => {
    expect(() =>
      validateDatasetAttachmentDraft({
        ...draft(),

        format: 'graphql',
      }),
    ).toThrow(
      'Dataset format must be csv or parquet',
    )
  })
})

// ============================================================
// 4. Attachment request validation
// ============================================================

describe('Dataset attachment requests', () => {
  it('validates a complete request', () => {
    expect(
      validateDatasetAttachmentDraft(
        draft(),
      ),
    ).toEqual(draft())
  })

  it('preserves exact dataset identifiers and versions', () => {
    const original = draft({
      datasetId: 'NASDAQ:AAPL',

      datasetVersion: 'Release-1.0',
    })

    expect(
      validateDatasetAttachmentDraft(
        original,
      ),
    ).toEqual(original)
  })

  it('does not trim or silently rewrite identifiers', () => {
    expect(() =>
      validateDatasetAttachmentDraft(
        draft({
          datasetId: ' AAPL ',
        }),
      ),
    ).toThrow('Dataset identifiers')
  })

  it('rejects a non-immutable version', () => {
    expect(() =>
      validateDatasetAttachmentDraft(
        draft({
          datasetVersion: 'latest',
        }),
      ),
    ).toThrow(
      'immutable dataset version',
    )
  })

  it('rejects invalid aliases', () => {
    expect(() =>
      validateDatasetAttachmentDraft(
        draft({
          alias: 'Prices',
        }),
      ),
    ).toThrow('Dataset aliases')
  })

  it('does not forward unknown request properties', () => {
    const result =
      validateDatasetAttachmentDraft({
        ...draft(),

        physicalPath: '/storage/private/data.csv',

        authorized: true,

        downloadUrl: 'unexpected',
      })

    expect(result).toEqual(draft())
  })

  it.each([
    null,
    [],
    {},
    'dataset',
  ])(
    'rejects malformed request objects',
    (value) => {
      expect(() =>
        validateDatasetAttachmentDraft(value),
      ).toThrow(ResearchApiError)
    },
  )
})

// ============================================================
// 5. Attachment response decoding
// ============================================================

describe('Dataset attachment response decoding', () => {
  it('decodes complete CSV attachment metadata', () => {
    expect(
      decodeDatasetAttachment(
        attachment(),
        PROJECT_ID,
      ),
    ).toEqual(attachment())
  })

  it('decodes Parquet attachment metadata', () => {
    const original = attachment({
      format: 'parquet',

      logicalFileName:
        'us_equities.parquet',
    })

    expect(
      decodeDatasetAttachment(
        original,
        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('rejects an attachment from another project', () => {
    expect(() =>
      decodeDatasetAttachment(
        attachment({
          projectId: OTHER_PROJECT_ID,
        }),
        PROJECT_ID,
      ),
    ).toThrow('another project')
  })

  it('rejects an unexpected attachment identity', () => {
    expect(() =>
      decodeDatasetAttachment(
        attachment(),
        PROJECT_ID,
        OTHER_ATTACHMENT_ID,
      ),
    ).toThrow('different dataset attachment')
  })

  it.each([
    '',
    'invalid',
    EMPTY_GUID,
  ])(
    'rejects invalid attachment identifiers',
    (id) => {
      expect(() =>
        decodeDatasetAttachment(
          attachment({ id }),
          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid dataset attachment identifier',
      )
    },
  )

  it('rejects invalid dataset identifiers in responses', () => {
    expect(() =>
      decodeDatasetAttachment(
        attachment({
          datasetId: 'invalid/path',
        }),
        PROJECT_ID,
      ),
    ).toThrow('Invalid dataset identifier')
  })

  it('rejects mutable version references in responses', () => {
    expect(() =>
      decodeDatasetAttachment(
        attachment({
          datasetVersion: 'latest',
        }),
        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid immutable dataset version',
    )
  })

  it('rejects invalid alias metadata', () => {
    expect(() =>
      decodeDatasetAttachment(
        attachment({
          alias: 'US_Equities',
        }),
        PROJECT_ID,
      ),
    ).toThrow('Invalid dataset alias')
  })

  it('rejects an unsupported format', () => {
    expect(() =>
      decodeDatasetAttachment(
        {
          ...attachment(),

          format: 'xlsx',
        },

        PROJECT_ID,
      ),
    ).toThrow('Unsupported dataset format')
  })

  it.each([
    '../us_equities.csv',
    '/data/us_equities.csv',
    'another.csv',
    'us_equities.parquet',
    'us_equities.csv\n',
  ])(
    'rejects inconsistent logical filenames',
    (logicalFileName) => {
      expect(() =>
        decodeDatasetAttachment(
          attachment({
            logicalFileName,
          }),
          PROJECT_ID,
        ),
      ).toThrow(
        'logical filename does not match',
      )
    },
  )

  it('rejects malformed timestamps', () => {
    expect(() =>
      decodeDatasetAttachment(
        attachment({
          createdAtUtc: 'invalid',
        }),
        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid dataset attachment creation timestamp',
    )
  })

  it('does not retain unknown response properties', () => {
    const result =
      decodeDatasetAttachment(
        {
          ...attachment(),

          physicalPath: '/private/data.csv',

          accessToken: 'unexpected',
        },

        PROJECT_ID,
      )

    expect(result)
      .not.toHaveProperty('physicalPath')

    expect(result)
      .not.toHaveProperty('accessToken')
  })

  it('returns an independent attachment object', () => {
    const original = attachment()

    const result =
      decodeDatasetAttachment(
        original,
        PROJECT_ID,
      )

    expect(result).not.toBe(original)

    result.alias = 'changed'

    expect(original.alias)
      .toBe('us_equities')
  })
})

// ============================================================
// 6. Catalog validation
// ============================================================

describe('Dataset attachment catalog validation', () => {
  it('accepts an empty attachment collection', () => {
    const original = catalog({
      items: [],
    })

    expect(
      decodeDatasetAttachmentList(
        original,
        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('accepts a complete catalog', () => {
    expect(
      decodeDatasetAttachmentList(
        catalog(),
        PROJECT_ID,
      ),
    ).toEqual(catalog())
  })

  it('rejects a catalog from another project', () => {
    expect(() =>
      decodeDatasetAttachmentList(
        catalog({
          projectId: OTHER_PROJECT_ID,
        }),

        PROJECT_ID,
      ),
    ).toThrow('another project')
  })

  it('rejects cross-project attachment metadata', () => {
    expect(() =>
      decodeDatasetAttachmentList(
        catalog({
          items: [
            attachment({
              projectId: OTHER_PROJECT_ID,
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow('another project')
  })

  it('rejects duplicate attachment identifiers', () => {
    expect(() =>
      decodeDatasetAttachmentList(
        catalog({
          items: [
            attachment(),

            attachment({
              alias: 'another',

              logicalFileName:
                'another.csv',
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Duplicate dataset attachment identifier',
    )
  })

  it('rejects duplicate aliases', () => {
    expect(() =>
      decodeDatasetAttachmentList(
        catalog({
          items: [
            attachment(),

            attachment({
              id: OTHER_ATTACHMENT_ID,
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow('Duplicate dataset alias')
  })

  it('accepts the same dataset under different aliases', () => {
    const original = catalog({
      items: [
        attachment(),

        attachment({
          id: OTHER_ATTACHMENT_ID,

          alias: 'equities_copy',

          logicalFileName:
            'equities_copy.csv',
        }),
      ],
    })

    expect(
      decodeDatasetAttachmentList(
        original,
        PROJECT_ID,
      ).items,
    ).toHaveLength(2)
  })

  it('accepts a full 32-attachment catalog', () => {
    expect(
      decodeDatasetAttachmentList(
        fullCatalog(),
        PROJECT_ID,
      ).items,
    ).toHaveLength(32)
  })

  it('rejects collections larger than 32 attachments', () => {
    expect(() =>
      decodeDatasetAttachmentList(
        catalog({
          items: Array(33).fill(
            attachment(),
          ),
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid dataset attachment collection',
    )
  })
})

// ============================================================
// 7. Catalog utilities
// ============================================================

describe('Dataset attachment catalog utilities', () => {
  it('finds an attachment by identifier', () => {
    expect(
      findDatasetAttachment(
        catalog(),
        ATTACHMENT_ID,
      ),
    ).toEqual(attachment())
  })

  it('returns null for unknown attachments', () => {
    expect(
      findDatasetAttachment(
        catalog(),
        OTHER_ATTACHMENT_ID,
      ),
    ).toBeNull()
  })

  it('detects an existing alias', () => {
    expect(
      isDatasetAliasAvailable(
        catalog(),
        'us_equities',
      ),
    ).toBe(false)
  })

  it('accepts a valid unused alias', () => {
    expect(
      isDatasetAliasAvailable(
        catalog(),
        'options_data',
      ),
    ).toBe(true)
  })

  it('rejects invalid aliases even when unused', () => {
    expect(
      isDatasetAliasAvailable(
        catalog(),
        'Invalid Alias',
      ),
    ).toBe(false)
  })

  it('allows attachments below the project limit', () => {
    expect(
      canAddDatasetAttachment(
        catalog(),
      ),
    ).toBe(true)
  })

  it('blocks additions to a full catalog', () => {
    expect(
      canAddDatasetAttachment(
        fullCatalog(),
      ),
    ).toBe(false)
  })
})

// ============================================================
// 8. Authenticated read operations
// ============================================================

describe('Dataset attachment HTTP retrieval', () => {
  it('loads the project attachment catalog', async () => {
    const {
      api,
      adapter,
    } = setup()

    const signal =
      new AbortController().signal

    expect(
      await adapter.list(
        PROJECT_ID,
        signal,
      ),
    ).toEqual(catalog())

    expect(api.listDatasetAttachments)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        signal,
      )
  })

  it('retrieves a specific attachment', async () => {
    const {
      api,
      adapter,
    } = setup()

    const signal =
      new AbortController().signal

    expect(
      await adapter.get(
        PROJECT_ID,
        ATTACHMENT_ID,
        signal,
      ),
    ).toEqual(attachment())

    expect(api.getDatasetAttachment)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        ATTACHMENT_ID,
        signal,
      )
  })

  it('rejects invalid project IDs before HTTP', async () => {
    const {
      api,
      adapter,
    } = setup()

    await expect(
      adapter.list('invalid'),
    ).rejects.toMatchObject({
      code:
        'INVALID_DATASET_ATTACHMENT_REQUEST',
    })

    expect(api.listDatasetAttachments)
      .not.toHaveBeenCalled()
  })

  it('rejects invalid attachment IDs before HTTP', async () => {
    const {
      api,
      adapter,
    } = setup()

    await expect(
      adapter.get(
        PROJECT_ID,
        EMPTY_GUID,
      ),
    ).rejects.toMatchObject({
      code:
        'INVALID_DATASET_ATTACHMENT_REQUEST',
    })

    expect(api.getDatasetAttachment)
      .not.toHaveBeenCalled()
  })

  it('preserves project ownership errors', async () => {
    const {
      api,
      adapter,
    } = setup()

    const error = new ResearchApiError(
      404,
      'PROJECT_NOT_FOUND',
      'Project not found.',
    )

    api.listDatasetAttachments
      .mockRejectedValueOnce(error)

    await expect(
      adapter.list(PROJECT_ID),
    ).rejects.toBe(error)
  })

  it('preserves missing attachment errors', async () => {
    const {
      api,
      adapter,
    } = setup()

    const error = new ResearchApiError(
      404,
      'DATASET_ATTACHMENT_NOT_FOUND',
      'Attachment not found.',
    )

    api.getDatasetAttachment
      .mockRejectedValueOnce(error)

    await expect(
      adapter.get(
        PROJECT_ID,
        ATTACHMENT_ID,
      ),
    ).rejects.toBe(error)
  })
})

// ============================================================
// 9. Attachment creation
// ============================================================

describe('Dataset attachment creation', () => {
  it('sends only authorized request fields', async () => {
    const {
      api,
      adapter,
    } = setup()

    const request = {
      ...draft(),

      physicalPath: '/private/data.csv',

      authorized: true,
    }

    expect(
      await adapter.create(
        PROJECT_ID,
        request,
      ),
    ).toEqual(attachment())

    expect(api.createDatasetAttachment)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        draft(),
      )
  })

  it('rejects invalid drafts before HTTP', async () => {
    const {
      api,
      adapter,
    } = setup()

    await expect(
      adapter.create(
        PROJECT_ID,

        draft({
          datasetVersion: 'latest',
        }),
      ),
    ).rejects.toMatchObject({
      code:
        'INVALID_DATASET_ATTACHMENT_REQUEST',
    })

    expect(api.createDatasetAttachment)
      .not.toHaveBeenCalled()
  })

  it('rejects an inconsistent mutation confirmation', async () => {
    const {
      api,
      adapter,
    } = setup()

    api.createDatasetAttachment
      .mockResolvedValueOnce(
        attachment({
          datasetVersion: 'another-version',
        }),
      )

    await expect(
      adapter.create(
        PROJECT_ID,
        draft(),
      ),
    ).rejects.toMatchObject({
      code:
        'INVALID_DATASET_ATTACHMENT_RESPONSE',
    })
  })

  it('preserves fail-closed dataset authorization errors', async () => {
    const {
      api,
      adapter,
    } = setup()

    const error = new ResearchApiError(
      404,

      'DATASET_UNAVAILABLE',

      'The requested dataset version or format is unavailable.',
    )

    api.createDatasetAttachment
      .mockRejectedValueOnce(error)

    await expect(
      adapter.create(
        PROJECT_ID,
        draft(),
      ),
    ).rejects.toBe(error)

    expect(api.createDatasetAttachment)
      .toHaveBeenCalledTimes(1)
  })

  it.each([
    'DATASET_ATTACHMENT_ALIAS_CONFLICT',

    'DATASET_ATTACHMENT_LIMIT_EXCEEDED',
  ])(
    'preserves backend conflict %s',
    async (code) => {
      const {
        api,
        adapter,
      } = setup()

      const error = new ResearchApiError(
        409,
        code,
        'Attachment conflict.',
      )

      api.createDatasetAttachment
        .mockRejectedValueOnce(error)

      await expect(
        adapter.create(
          PROJECT_ID,
          draft(),
        ),
      ).rejects.toBe(error)
    },
  )

  it('does not retry an uncertain attachment creation', async () => {
    const {
      api,
      adapter,
    } = setup()

    api.createDatasetAttachment
      .mockRejectedValueOnce(
        new Error('Connection lost'),
      )

    await expect(
      adapter.create(
        PROJECT_ID,
        draft(),
      ),
    ).rejects.toThrow(
      'Connection lost',
    )

    expect(api.createDatasetAttachment)
      .toHaveBeenCalledTimes(1)
  })
})

// ============================================================
// 10. Attachment deletion
// ============================================================

describe('Dataset attachment removal', () => {
  it('removes the reference without a version or revision', async () => {
    const {
      api,
      adapter,
    } = setup()

    await adapter.remove(
      PROJECT_ID,
      ATTACHMENT_ID,
    )

    expect(api.deleteDatasetAttachment)
      .toHaveBeenCalledWith(
        PROJECT_ID,
        ATTACHMENT_ID,
      )
  })

  it('rejects invalid attachment IDs', async () => {
    const {
      api,
      adapter,
    } = setup()

    await expect(
      adapter.remove(
        PROJECT_ID,
        EMPTY_GUID,
      ),
    ).rejects.toMatchObject({
      code:
        'INVALID_DATASET_ATTACHMENT_REQUEST',
    })

    expect(api.deleteDatasetAttachment)
      .not.toHaveBeenCalled()
  })

  it('does not retry an uncertain deletion', async () => {
    const {
      api,
      adapter,
    } = setup()

    api.deleteDatasetAttachment
      .mockRejectedValueOnce(
        new Error('Connection lost'),
      )

    await expect(
      adapter.remove(
        PROJECT_ID,
        ATTACHMENT_ID,
      ),
    ).rejects.toThrow(
      'Connection lost',
    )

    expect(api.deleteDatasetAttachment)
      .toHaveBeenCalledTimes(1)
  })
})

// ============================================================
// 11. Read cancellation
// ============================================================

describe('Dataset attachment read cancellation', () => {
  it('does not start an already cancelled catalog request', async () => {
    const {
      api,
      adapter,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      adapter.list(
        PROJECT_ID,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.listDatasetAttachments)
      .not.toHaveBeenCalled()
  })

  it('ignores a catalog response after cancellation', async () => {
    const {
      api,
      adapter,
    } = setup()

    const controller =
      new AbortController()

    api.listDatasetAttachments
      .mockImplementationOnce(async () => {
        controller.abort()

        return catalog()
      })

    await expect(
      adapter.list(
        PROJECT_ID,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })
  })

  it('ignores a detail response after cancellation', async () => {
    const {
      api,
      adapter,
    } = setup()

    const controller =
      new AbortController()

    api.getDatasetAttachment
      .mockImplementationOnce(async () => {
        controller.abort()

        return attachment()
      })

    await expect(
      adapter.get(
        PROJECT_ID,
        ATTACHMENT_ID,
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })
  })
})

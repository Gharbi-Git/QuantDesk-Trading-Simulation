import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createResearchBlueprintCatalog,
  decodeResearchBlueprintCatalog,
  findResearchBlueprint,
  getResearchBlueprintIdentity,
  validateResearchBlueprint,
} from '../api/researchBlueprintCatalog'

import type {
  ResearchBlueprintCatalogTransport,
} from '../api/researchBlueprintCatalog'

import {
  ResearchApiError,
} from '../api/researchApi'

import type {
  ResearchBlueprintResponse,
} from '../api/researchContracts'

// ============================================================
// 1. Fixtures
// ============================================================

function modular(
  overrides: Partial<ResearchBlueprintResponse> = {},
): ResearchBlueprintResponse {
  return {
    identifier: 'modular',

    version: '1.0',

    displayName: 'Modular Quantitative Research',

    description:
      'Organize reusable quantitative research modules.',

    complexity: 'intermediate',

    recommendedApplications: [
      'Derivative pricing',
      'Portfolio optimization',
      'Quantitative risk modeling',
    ],

    methodology: [
      'Define the financial problem.',
      'Implement numerical components.',
      'Evaluate numerical accuracy.',
    ],

    nodes: [
      {
        path: 'main.py',

        kind: 'file',

        description:
          'Research entry point.',
      },

      {
        path: 'src',

        kind: 'folder',

        description:
          'Reusable research source.',
      },

      {
        path: 'src/models',

        kind: 'folder',

        description:
          'Mathematical models.',
      },

      {
        path: 'src/models/pricing.py',

        kind: 'file',

        description:
          'Financial pricing models.',
      },
    ],

    suggestedEntryPoint: 'main.py',

    ...overrides,
  }
}

function blank(): ResearchBlueprintResponse {
  return {
    identifier: 'blank',

    version: '1.0',

    displayName: 'Blank Workspace',

    description:
      'An unrestricted research workspace.',

    complexity: 'unrestricted',

    recommendedApplications: [
      'Independent quantitative research',
    ],

    methodology: [
      'Define your own research methodology.',
    ],

    nodes: [],

    suggestedEntryPoint: null,
  }
}

function setup() {
  const api = {
    listBlueprints:
      vi.fn<
        ResearchBlueprintCatalogTransport[
          'listBlueprints'
        ]
      >(),

    getBlueprint:
      vi.fn<
        ResearchBlueprintCatalogTransport[
          'getBlueprint'
        ]
      >(),
  }

  api.listBlueprints.mockResolvedValue({
    items: [
      blank(),
      modular(),
    ],
  })

  api.getBlueprint.mockResolvedValue(
    modular(),
  )

  const catalog =
    createResearchBlueprintCatalog(api)

  return {
    api,
    catalog,
  }
}

// ============================================================
// 2. Blueprint metadata validation
// ============================================================

describe('Research blueprint validation', () => {
  it('validates a modular quantitative blueprint', () => {
    expect(
      validateResearchBlueprint(
        modular(),
      ),
    ).toEqual(modular())
  })

  it('accepts an empty blank workspace', () => {
    expect(
      validateResearchBlueprint(
        blank(),
      ),
    ).toEqual(blank())
  })

  it.each([
    'blank',
    'exploratory',
    'modular',
    'experiment',
    'pipeline',
  ])(
    'recognizes the selectable identifier %s',
    (identifier) => {
      const result =
        validateResearchBlueprint({
          ...blank(),

          identifier,
        })

      expect(result.identifier)
        .toBe(identifier)
    },
  )

  it.each([
    'momentum',
    'options',
    'unknown',
    'MODULAR',
    '',
  ])(
    'rejects unsupported identifier %s',
    (identifier) => {
      expect(() =>
        validateResearchBlueprint({
          ...modular(),

          identifier,
        }),
      ).toThrow(
        'Unsupported research blueprint identifier',
      )
    },
  )

  it.each([
    'unrestricted',
    'lightweight',
    'intermediate',
    'advanced',
  ])(
    'accepts complexity %s',
    (complexity) => {
      expect(
        validateResearchBlueprint({
          ...modular(),

          complexity,
        }).complexity,
      ).toBe(complexity)
    },
  )

  it('rejects an invalid complexity', () => {
    expect(() =>
      validateResearchBlueprint({
        ...modular(),

        complexity: 'expert',
      }),
    ).toThrow(
      'Invalid research blueprint complexity',
    )
  })

  it('preserves a version supplied by the server', () => {
    expect(
      validateResearchBlueprint(
        modular({
          version: '2.0',
        }),
      ).version,
    ).toBe('2.0')
  })

  it.each([
    '',
    ' ',
    ' 1.0',
    '1.0 ',
    '1. 0',
    null,
    1,
  ])(
    'rejects malformed version %s',
    (version) => {
      expect(() =>
        validateResearchBlueprint({
          ...modular(),

          version,
        }),
      ).toThrow(
        'Invalid research blueprint version',
      )
    },
  )

  it('requires a display name', () => {
    expect(() =>
      validateResearchBlueprint({
        ...modular(),

        displayName: '',
      }),
    ).toThrow(
      'Invalid blueprint display name',
    )
  })

  it('requires a nonempty methodology', () => {
    expect(() =>
      validateResearchBlueprint({
        ...modular(),

        methodology: [],
      }),
    ).toThrow(
      'Invalid blueprint methodology',
    )
  })

  it('rejects malformed recommended applications', () => {
    expect(() =>
      validateResearchBlueprint({
        ...modular(),

        recommendedApplications: [
          'Portfolio optimization',
          100,
        ],
      }),
    ).toThrow(
      'Invalid blueprint recommended applications',
    )
  })

  it('strips fields outside the discovery contract', () => {
    const result =
      validateResearchBlueprint({
        ...modular(),

        ownerUserId: 'unexpected',

        nodes: [
          {
            path: 'main.py',

            kind: 'file',

            description: 'Entry point.',

            content: 'unexpected source',
          },
        ],
      })

    expect(result)
      .not.toHaveProperty('ownerUserId')

    expect(result.nodes[0])
      .not.toHaveProperty('content')
  })
})

// ============================================================
// 3. Blueprint hierarchy validation
// ============================================================

describe('Research blueprint hierarchy validation', () => {
  it('accepts children appearing before their parents', () => {
    const definition = modular()

    definition.nodes.reverse()

    expect(
      validateResearchBlueprint(definition)
        .nodes,
    ).toEqual(definition.nodes)
  })

  it('rejects an unsupported node kind', () => {
    expect(() =>
      validateResearchBlueprint({
        ...blank(),

        nodes: [
          {
            path: 'model.py',

            kind: 'symlink',

            description: 'Unsupported node.',
          },
        ],
      }),
    ).toThrow(
      'Invalid blueprint node kind',
    )
  })

  it.each([
    '',
    '/main.py',
    '../main.py',
    'src/../main.py',
    'src//main.py',
    'src/./main.py',
    'src\\main.py',
    'C:/main.py',
    'main.py/',
    'main.py.',
  ])(
    'rejects invalid source path %s',
    (path) => {
      expect(() =>
        validateResearchBlueprint({
          ...blank(),

          nodes: [
            {
              path,

              kind: 'file',

              description: 'Invalid source path.',
            },
          ],
        }),
      ).toThrow(
        'Invalid blueprint node path',
      )
    },
  )

  it('rejects duplicate paths', () => {
    const definition = modular()

    definition.nodes.push({
      ...definition.nodes[0],
    })

    expect(() =>
      validateResearchBlueprint(
        definition,
      ),
    ).toThrow(
      'Duplicate blueprint node path',
    )
  })

  it('rejects case-insensitive duplicate paths', () => {
    const definition = modular()

    definition.nodes.push({
      path: 'MAIN.PY',

      kind: 'file',

      description: 'Duplicate source.',
    })

    expect(() =>
      validateResearchBlueprint(
        definition,
      ),
    ).toThrow(
      'Duplicate blueprint node path',
    )
  })

  it('rejects a node with a missing parent folder', () => {
    expect(() =>
      validateResearchBlueprint({
        ...blank(),

        nodes: [
          {
            path: 'missing/model.py',

            kind: 'file',

            description: 'Orphan source.',
          },
        ],
      }),
    ).toThrow(
      'invalid parent folder',
    )
  })

  it('rejects a file used as a parent folder', () => {
    expect(() =>
      validateResearchBlueprint({
        ...blank(),

        nodes: [
          {
            path: 'main.py',

            kind: 'file',

            description: 'Source file.',
          },
          {
            path: 'main.py/model.py',

            kind: 'file',

            description: 'Invalid child.',
          },
        ],
      }),
    ).toThrow(
      'invalid parent folder',
    )
  })
})

// ============================================================
// 4. Suggested entry points
// ============================================================

describe('Research blueprint entry points', () => {
  it('accepts an existing Python entry point', () => {
    expect(
      validateResearchBlueprint(
        modular(),
      ).suggestedEntryPoint,
    ).toBe('main.py')
  })

  it('accepts a nested Python entry point', () => {
    expect(
      validateResearchBlueprint(
        modular({
          suggestedEntryPoint:
            'src/models/pricing.py',
        }),
      ).suggestedEntryPoint,
    ).toBe('src/models/pricing.py')
  })

  it('rejects a missing entry point', () => {
    expect(() =>
      validateResearchBlueprint(
        modular({
          suggestedEntryPoint:
            'missing.py',
        }),
      ),
    ).toThrow(
      'must reference an existing Python file',
    )
  })

  it('rejects a folder as an entry point', () => {
    expect(() =>
      validateResearchBlueprint(
        modular({
          suggestedEntryPoint: 'src',
        }),
      ),
    ).toThrow(
      'must reference an existing Python file',
    )
  })

  it('rejects a non-Python file as an entry point', () => {
    const definition = modular()

    definition.nodes.push({
      path: 'README.md',

      kind: 'file',

      description: 'Documentation.',
    })

    definition.suggestedEntryPoint =
      'README.md'

    expect(() =>
      validateResearchBlueprint(
        definition,
      ),
    ).toThrow(
      'must reference an existing Python file',
    )
  })
})

// ============================================================
// 5. Active catalog validation
// ============================================================

describe('Research blueprint catalog decoding', () => {
  it('preserves backend catalog ordering', () => {
    const items = [
      modular(),
      blank(),
    ]

    expect(
      decodeResearchBlueprintCatalog({
        items,
      }),
    ).toEqual(items)
  })

  it('accepts an empty active catalog', () => {
    expect(
      decodeResearchBlueprintCatalog({
        items: [],
      }),
    ).toEqual([])
  })

  it.each([
    null,
    [],
    {},
    { items: null },
    { items: {} },
  ])(
    'rejects malformed catalog metadata',
    (value) => {
      expect(() =>
        decodeResearchBlueprintCatalog(
          value,
        ),
      ).toThrow(
        'Invalid research blueprint catalog',
      )
    },
  )

  it('rejects duplicate active identifiers', () => {
    expect(() =>
      decodeResearchBlueprintCatalog({
        items: [
          modular(),
          modular(),
        ],
      }),
    ).toThrow(
      'Duplicate active research blueprint',
    )
  })

  it('rejects multiple active versions of one identifier', () => {
    expect(() =>
      decodeResearchBlueprintCatalog({
        items: [
          modular({
            version: '1.0',
          }),
          modular({
            version: '2.0',
          }),
        ],
      }),
    ).toThrow(
      'Duplicate active research blueprint',
    )
  })

  it('rejects the whole catalog if one entry is malformed', () => {
    expect(() =>
      decodeResearchBlueprintCatalog({
        items: [
          blank(),
          {
            ...modular(),

            identifier: 'invalid',
          },
        ],
      }),
    ).toThrow(ResearchApiError)
  })

  it('returns independent metadata objects', () => {
    const original = modular()

    const result =
      decodeResearchBlueprintCatalog({
        items: [original],
      })

    result[0].nodes[0].description =
      'Changed description.'

    result[0].methodology.push(
      'Additional step.',
    )

    expect(
      original.nodes[0].description,
    ).toBe('Research entry point.')

    expect(original.methodology)
      .toHaveLength(3)
  })
})

// ============================================================
// 6. Exact blueprint selection
// ============================================================

describe('Research blueprint identity', () => {
  it('preserves the selected identifier and version', () => {
    expect(
      getResearchBlueprintIdentity(
        modular({
          version: '2.0',
        }),
      ),
    ).toEqual({
      identifier: 'modular',

      version: '2.0',
    })
  })

  it('finds the exact selected version', () => {
    const definition = modular()

    expect(
      findResearchBlueprint(
        [
          blank(),
          definition,
        ],

        {
          identifier: 'modular',

          version: '1.0',
        },
      ),
    ).toBe(definition)
  })

  it('never silently replaces an unavailable version', () => {
    expect(
      findResearchBlueprint(
        [
          modular({
            version: '2.0',
          }),
        ],

        {
          identifier: 'modular',

          version: '1.0',
        },
      ),
    ).toBeNull()
  })

  it('returns null for an unavailable identifier', () => {
    expect(
      findResearchBlueprint(
        [blank()],

        {
          identifier: 'pipeline',

          version: '1.0',
        },
      ),
    ).toBeNull()
  })
})

// ============================================================
// 7. Backend discovery
// ============================================================

describe('Research blueprint HTTP adapter', () => {
  it('loads the active catalog from the backend', async () => {
    const {
      api,
      catalog,
    } = setup()

    const signal =
      new AbortController().signal

    const result =
      await catalog.listActive(signal)

    expect(api.listBlueprints)
      .toHaveBeenCalledWith(signal)

    expect(result)
      .toEqual([
        blank(),
        modular(),
      ])
  })

  it('requests the active blueprint definition', async () => {
    const {
      api,
      catalog,
    } = setup()

    await catalog.get('modular')

    expect(api.getBlueprint)
      .toHaveBeenCalledWith(
        'modular',
        undefined,
        undefined,
      )
  })

  it('requests the exact blueprint version', async () => {
    const {
      api,
      catalog,
    } = setup()

    const signal =
      new AbortController().signal

    await catalog.get(
      'modular',
      '1.0',
      signal,
    )

    expect(api.getBlueprint)
      .toHaveBeenCalledWith(
        'modular',
        '1.0',
        signal,
      )
  })

  it('rejects a mismatched response identifier', async () => {
    const {
      api,
      catalog,
    } = setup()

    api.getBlueprint.mockResolvedValueOnce(
      blank(),
    )

    await expect(
      catalog.get('modular'),
    ).rejects.toMatchObject({
      code: 'INVALID_BLUEPRINT_RESPONSE',
    })
  })

  it('rejects a mismatched requested version', async () => {
    const {
      api,
      catalog,
    } = setup()

    api.getBlueprint.mockResolvedValueOnce(
      modular({
        version: '2.0',
      }),
    )

    await expect(
      catalog.get(
        'modular',
        '1.0',
      ),
    ).rejects.toThrow(
      'different blueprint version',
    )
  })

  it('does not send a malformed version request', async () => {
    const {
      api,
      catalog,
    } = setup()

    await expect(
      catalog.get(
        'modular',
        '',
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_BLUEPRINT_REQUEST',
    })

    expect(api.getBlueprint)
      .not.toHaveBeenCalled()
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

    api.listBlueprints.mockRejectedValueOnce(
      error,
    )

    await expect(
      catalog.listActive(),
    ).rejects.toBe(error)
  })

  it('preserves unavailable blueprint errors', async () => {
    const {
      api,
      catalog,
    } = setup()

    const error = new ResearchApiError(
      404,

      'BLUEPRINT_NOT_FOUND',

      'The requested blueprint was not found.',
    )

    api.getBlueprint.mockRejectedValueOnce(
      error,
    )

    await expect(
      catalog.get(
        'modular',
        '2.0',
      ),
    ).rejects.toBe(error)
  })
})

// ============================================================
// 8. Cancellation
// ============================================================

describe('Research blueprint request cancellation', () => {
  it('does not load an already cancelled catalog', async () => {
    const {
      api,
      catalog,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      catalog.listActive(
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.listBlueprints)
      .not.toHaveBeenCalled()
  })

  it('does not request an already cancelled definition', async () => {
    const {
      api,
      catalog,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      catalog.get(
        'modular',
        '1.0',
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.getBlueprint)
      .not.toHaveBeenCalled()
  })

  it('rejects a response arriving after cancellation', async () => {
    const {
      api,
      catalog,
    } = setup()

    const controller =
      new AbortController()

    api.listBlueprints.mockImplementationOnce(
      async () => {
        controller.abort()

        return {
          items: [modular()],
        }
      },
    )

    await expect(
      catalog.listActive(
        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })
  })
})
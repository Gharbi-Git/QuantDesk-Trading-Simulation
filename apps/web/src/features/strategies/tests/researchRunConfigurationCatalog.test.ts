import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  createResearchRunConfigurationCatalog,
  decodeServerRunConfiguration,
  decodeServerRunConfigurationView,
  decodeServerRunConfigurationList,
  findServerRunConfiguration,
  matchesRunConfigurationWorkspace,
  projectServerRunSettings,
  SERVER_EXECUTION_MODES,
  SERVER_RUN_CONFIGURATION_LIMIT,
} from '../api/researchRunConfigurationCatalog'

import type {
  ResearchRunConfigurationTransport,
  ServerRunConfiguration,
  ServerRunConfigurationView,
  ServerRunConfigurationList,
} from '../api/researchRunConfigurationCatalog'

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

const CONFIGURATION_ID =
  '33333333-3333-4333-8333-333333333333'

const OTHER_CONFIGURATION_ID =
  '44444444-4444-4444-8444-444444444444'

const REVISION_ID =
  '55555555-5555-4555-8555-555555555555'

const OTHER_REVISION_ID =
  '66666666-6666-4666-8666-666666666666'

const EMPTY_GUID =
  '00000000-0000-0000-0000-000000000000'

const TIMESTAMP =
  '2026-12-03T12:00:00Z'

function configuration(
  overrides:
    Partial<ServerRunConfiguration> = {},
): ServerRunConfiguration {
  return {
    id: CONFIGURATION_ID,

    projectId: PROJECT_ID,

    name: 'Volatility research',

    entryPointFileId: 'signals',

    mode: 'research',

    environmentProfileId: null,

    resourceProfileId: null,

    parameters: {
      lookback: 252,

      confidenceLevel: 0.95,

      simulations: 10000,
    },

    version: 0,

    createdAtUtc: TIMESTAMP,

    updatedAtUtc: TIMESTAMP,

    ...overrides,
  }
}

function view(
  overrides:
    Partial<ServerRunConfigurationView> = {},
): ServerRunConfigurationView {
  return {
    configuration: configuration(),

    entryPoint: {
      status: 'available',

      path: 'src/signals.py',

      isAvailable: true,
    },

    workspaceRevisionId: REVISION_ID,

    ...overrides,
  }
}

function catalog(
  overrides:
    Partial<ServerRunConfigurationList> = {},
): ServerRunConfigurationList {
  return {
    projectId: PROJECT_ID,

    currentRevisionId: REVISION_ID,

    currentRevisionNumber: 5,

    items: [
      view(),
    ],

    ...overrides,
  }
}

function setup() {
  const api = {
    listRunConfigurations:
      vi.fn<
        ResearchRunConfigurationTransport[
          'listRunConfigurations'
        ]
      >(),

    getRunConfiguration:
      vi.fn<
        ResearchRunConfigurationTransport[
          'getRunConfiguration'
        ]
      >(),
  }

  api.listRunConfigurations.mockResolvedValue(
    catalog(),
  )

  api.getRunConfiguration.mockResolvedValue(
    view(),
  )

  const adapter =
    createResearchRunConfigurationCatalog(api)

  return {
    api,

    adapter,
  }
}

// ============================================================
// 2. Valid configuration metadata
// ============================================================

describe('Server run configuration decoding', () => {
  it('decodes complete server configuration metadata', () => {
    expect(
      decodeServerRunConfiguration(
        configuration(),
        PROJECT_ID,
      ),
    ).toEqual(configuration())
  })

  it.each(SERVER_EXECUTION_MODES)(
    'accepts execution mode %s',
    (mode) => {
      expect(
        decodeServerRunConfiguration(
          configuration({ mode }),

          PROJECT_ID,
        ).mode,
      ).toBe(mode)
    },
  )

  it('accepts optional default execution profiles', () => {
    const result =
      decodeServerRunConfiguration(
        configuration(),

        PROJECT_ID,
      )

    expect(result.environmentProfileId)
      .toBeNull()

    expect(result.resourceProfileId)
      .toBeNull()
  })

  it('preserves explicitly selected execution profiles', () => {
    const original = configuration({
      environmentProfileId: 'python-research:1.0',

      resourceProfileId: 'cpu-standard',
    })

    expect(
      decodeServerRunConfiguration(
        original,
        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('accepts a configuration at version zero', () => {
    expect(
      decodeServerRunConfiguration(
        configuration({ version: 0 }),
        PROJECT_ID,
      ).version,
    ).toBe(0)
  })

  it('accepts updated configuration versions', () => {
    expect(
      decodeServerRunConfiguration(
        configuration({ version: 8 }),
        PROJECT_ID,
      ).version,
    ).toBe(8)
  })

  it('accepts backend timestamps with fractional seconds', () => {
    const timestamp =
      '2026-12-03T12:00:00.1234567Z'

    const result =
      decodeServerRunConfiguration(
        configuration({
          updatedAtUtc: timestamp,
        }),

        PROJECT_ID,
      )

    expect(result.updatedAtUtc)
      .toBe(timestamp)
  })

  it('does not expose unexpected response fields', () => {
    const result =
      decodeServerRunConfiguration(
        {
          ...configuration(),

          ownerUserId: 'unexpected-owner',

          secret: 'unexpected-field',
        },

        PROJECT_ID,
      )

    expect(result)
      .not.toHaveProperty('ownerUserId')

    expect(result)
      .not.toHaveProperty('secret')
  })
})

// ============================================================
// 3. Configuration identity and metadata validation
// ============================================================

describe('Run configuration metadata validation', () => {
  it('rejects another project identity', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration({
          projectId: OTHER_PROJECT_ID,
        }),

        PROJECT_ID,
      ),
    ).toThrow('another project')
  })

  it('rejects an unexpected configuration identity', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration(),

        PROJECT_ID,

        OTHER_CONFIGURATION_ID,
      ),
    ).toThrow('different run configuration')
  })

  it.each([
    '',
    'invalid',
    EMPTY_GUID,
  ])(
    'rejects invalid configuration ID %s',
    (id) => {
      expect(() =>
        decodeServerRunConfiguration(
          configuration({ id }),
          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid run configuration identifier',
      )
    },
  )

  it.each([
    '',
    '   ',
    ' Untrimmed ',
    'name\nwith control characters',
    'a'.repeat(81),
  ])(
    'rejects invalid configuration names',
    (name) => {
      expect(() =>
        decodeServerRunConfiguration(
          configuration({ name }),
          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid run configuration name',
      )
    },
  )

  it.each([
    '',
    '../signals.py',
    'src/signals.py',
    'invalid identifier',
    'x'.repeat(129),
  ])(
    'rejects invalid entry-point identifiers',
    (entryPointFileId) => {
      expect(() =>
        decodeServerRunConfiguration(
          configuration({
            entryPointFileId,
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid Python entry-point identifier',
      )
    },
  )

  it('rejects unsupported execution modes', () => {
    expect(() =>
      decodeServerRunConfiguration(
        {
          ...configuration(),

          mode: 'unsupported-mode',
        },

        PROJECT_ID,
      ),
    ).toThrow(
      'Unsupported research execution mode',
    )
  })

  it('rejects invalid environment profiles', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration({
          environmentProfileId: '../environment',
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid execution profile identifier',
    )
  })

  it.each([
    -1,
    1.5,
    Number.NaN,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects invalid configuration versions',
    (version) => {
      expect(() =>
        decodeServerRunConfiguration(
          configuration({ version }),
          PROJECT_ID,
        ),
      ).toThrow(
        'Invalid run configuration version',
      )
    },
  )

  it('rejects a mutation time preceding creation', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration({
          updatedAtUtc:
            '2026-12-02T12:00:00Z',
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid run configuration lifecycle timestamps',
    )
  })

  it('rejects malformed timestamps', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration({
          updatedAtUtc: 'invalid timestamp',
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid run configuration lifecycle timestamps',
    )
  })
})

// ============================================================
// 4. Execution parameter validation
// ============================================================

describe('Server execution parameters', () => {
  it('accepts an empty parameter object', () => {
    expect(
      decodeServerRunConfiguration(
        configuration({
          parameters: {},
        }),

        PROJECT_ID,
      ).parameters,
    ).toEqual({})
  })

  it('preserves nested parameter documents', () => {
    const parameters = {
      lookback: 252,

      symbols: [
        'AAPL',
        'MSFT',
      ],

      risk: {
        maximumExposure: 0.05,

        enabled: true,

        override: null,
      },
    }

    expect(
      decodeServerRunConfiguration(
        configuration({ parameters }),

        PROJECT_ID,
      ).parameters,
    ).toEqual(parameters)
  })

  it('returns independent nested parameter objects', () => {
    const original = configuration({
      parameters: {
        risk: {
          limit: 0.05,
        },
      },
    })

    const decoded =
      decodeServerRunConfiguration(
        original,

        PROJECT_ID,
      )

    expect(decoded.parameters)
      .not.toBe(original.parameters)

    expect(decoded.parameters.risk)
      .not.toBe(original.parameters.risk)
  })

  it.each([
    null,
    [],
    'parameters',
    123,
    true,
  ])(
    'rejects a non-object parameter document',
    (parameters) => {
      expect(() =>
        decodeServerRunConfiguration(
          {
            ...configuration(),

            parameters,
          },

          PROJECT_ID,
        ),
      ).toThrow(
        'Execution parameters must be a JSON object',
      )
    },
  )

  it.each([
    Number.NaN,
    Number.POSITIVE_INFINITY,
    Number.MAX_SAFE_INTEGER + 1,
  ])(
    'rejects unsafe parameter numbers',
    (number) => {
      expect(() =>
        decodeServerRunConfiguration(
          configuration({
            parameters: {
              number,
            },
          }),

          PROJECT_ID,
        ),
      ).toThrow(
        'cannot be represented safely',
      )
    },
  )

  it('rejects excessively long strings', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration({
          parameters: {
            text: 'a'.repeat(8193),
          },
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'string exceeds its size limit',
    )
  })

  it('rejects excessively long property names', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration({
          parameters: {
            ['a'.repeat(129)]: true,
          },
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'property name is too long',
    )
  })

  it('rejects oversized parameter arrays', () => {
    expect(() =>
      decodeServerRunConfiguration(
        configuration({
          parameters: {
            values: Array(129).fill(1),
          },
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'array contains too many items',
    )
  })

  it('rejects unsupported parameter values', () => {
    expect(() =>
      decodeServerRunConfiguration(
        {
          ...configuration(),

          parameters: {
            invalid: undefined,
          },
        },

        PROJECT_ID,
      ),
    ).toThrow(
      'Unsupported execution parameter value',
    )
  })

  it('rejects excessive parameter nesting', () => {
    let parameters: Record<string, unknown> = {}

    for (let index = 0; index < 18; index++) {
      parameters = {
        child: parameters,
      }
    }

    expect(() =>
      decodeServerRunConfiguration(
        {
          ...configuration(),

          parameters,
        },

        PROJECT_ID,
      ),
    ).toThrow(
      'structural limits',
    )
  })

  it('preserves JSON property names without changing prototypes', () => {
    const parameters = JSON.parse(
      '{"__proto__":{"value":123}}',
    )

    const result =
      decodeServerRunConfiguration(
        configuration({ parameters }),

        PROJECT_ID,
      )

    expect(
      Object.getPrototypeOf(result.parameters),
    ).toBe(Object.prototype)

    expect(
      Object.hasOwn(
        result.parameters,
        '__proto__',
      ),
    ).toBe(true)

    expect(result.parameters.__proto__)
      .toEqual({
        value: 123,
      })
  })
})

// ============================================================
// 5. Entry-point availability
// ============================================================

describe('Server configuration entry-point resolution', () => {
  it('accepts an available Python script', () => {
    expect(
      decodeServerRunConfigurationView(
        view(),

        PROJECT_ID,
      ).entryPoint,
    ).toEqual({
      status: 'available',

      path: 'src/signals.py',

      isAvailable: true,
    })
  })

  it('preserves configurations with missing scripts', () => {
    const original = view({
      entryPoint: {
        status: 'missing',

        path: null,

        isAvailable: false,
      },
    })

    expect(
      decodeServerRunConfigurationView(
        original,

        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('preserves references to non-Python nodes', () => {
    const original = view({
      entryPoint: {
        status: 'not-python-file',

        path: 'README.md',

        isAvailable: false,
      },
    })

    expect(
      decodeServerRunConfigurationView(
        original,

        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('accepts a configuration without a saved workspace', () => {
    const original = view({
      workspaceRevisionId: null,

      entryPoint: {
        status: 'no-saved-workspace',

        path: null,

        isAvailable: false,
      },
    })

    expect(
      decodeServerRunConfigurationView(
        original,

        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('rejects inconsistent availability flags', () => {
    expect(() =>
      decodeServerRunConfigurationView(
        view({
          entryPoint: {
            status: 'available',

            path: 'signals.py',

            isAvailable: false,
          },
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Entry-point availability is inconsistent',
    )
  })

  it('rejects available entry points without paths', () => {
    expect(() =>
      decodeServerRunConfigurationView(
        view({
          entryPoint: {
            status: 'available',

            path: null,

            isAvailable: true,
          },
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'resolved entry-point path is missing',
    )
  })

  it('rejects unexpected paths for missing nodes', () => {
    expect(() =>
      decodeServerRunConfigurationView(
        view({
          entryPoint: {
            status: 'missing',

            path: 'missing.py',

            isAvailable: false,
          },
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'unexpected path',
    )
  })

  it('rejects non-Python available entry points', () => {
    expect(() =>
      decodeServerRunConfigurationView(
        view({
          entryPoint: {
            status: 'available',

            path: 'README.md',

            isAvailable: true,
          },
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'not a Python script',
    )
  })

  it('rejects an available entry point without a saved revision', () => {
    expect(() =>
      decodeServerRunConfigurationView(
        view({
          workspaceRevisionId: null,
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'does not match the saved workspace',
    )
  })
})

// ============================================================
// 6. Complete catalog validation
// ============================================================

describe('Server run configuration catalog', () => {
  it('decodes a complete configuration catalog', () => {
    expect(
      decodeServerRunConfigurationList(
        catalog(),

        PROJECT_ID,
      ),
    ).toEqual(catalog())
  })

  it('accepts an empty server catalog', () => {
    const original = catalog({
      items: [],
    })

    expect(
      decodeServerRunConfigurationList(
        original,

        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('accepts a project without committed source', () => {
    const original = catalog({
      currentRevisionId: null,

      currentRevisionNumber: 0,

      items: [],
    })

    expect(
      decodeServerRunConfigurationList(
        original,

        PROJECT_ID,
      ),
    ).toEqual(original)
  })

  it('rejects a catalog belonging to another project', () => {
    expect(() =>
      decodeServerRunConfigurationList(
        catalog({
          projectId: OTHER_PROJECT_ID,
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'another project',
    )
  })

  it('rejects an inconsistent current revision pointer', () => {
    expect(() =>
      decodeServerRunConfigurationList(
        catalog({
          currentRevisionId: null,
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'current workspace revision is inconsistent',
    )
  })

  it('rejects configurations resolved against a different revision', () => {
    expect(() =>
      decodeServerRunConfigurationList(
        catalog({
          items: [
            view({
              workspaceRevisionId:
                OTHER_REVISION_ID,
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'different workspace revision',
    )
  })

  it('rejects duplicate configuration identifiers', () => {
    expect(() =>
      decodeServerRunConfigurationList(
        catalog({
          items: [
            view(),

            view({
              configuration:
                configuration({
                  name: 'Another configuration',
                }),
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Duplicate run configuration identifier',
    )
  })

  it('rejects duplicate configuration names', () => {
    expect(() =>
      decodeServerRunConfigurationList(
        catalog({
          items: [
            view(),

            view({
              configuration:
                configuration({
                  id: OTHER_CONFIGURATION_ID,
                }),
            }),
          ],
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Duplicate run configuration name',
    )
  })

  it('accepts the maximum configuration count', () => {
    const items = Array.from(
      {
        length: SERVER_RUN_CONFIGURATION_LIMIT,
      },

      (_, index) =>
        view({
          configuration:
            configuration({
              id:
                '77777777-7777-4777-8777-'
                + String(index + 1)
                  .padStart(12, '0'),

              name: `Configuration ${index + 1}`,
            }),
        }),
    )

    expect(
      decodeServerRunConfigurationList(
        catalog({ items }),

        PROJECT_ID,
      ).items,
    ).toHaveLength(50)
  })

  it('rejects oversized configuration collections', () => {
    expect(() =>
      decodeServerRunConfigurationList(
        catalog({
          items: Array(51).fill(view()),
        }),

        PROJECT_ID,
      ),
    ).toThrow(
      'Invalid run configuration collection',
    )
  })

  it.each([
    null,
    [],
    {},
    'invalid',
  ])(
    'rejects malformed catalog responses',
    (value) => {
      expect(() =>
        decodeServerRunConfigurationList(
          value,

          PROJECT_ID,
        ),
      ).toThrow(ResearchApiError)
    },
  )
})

// ============================================================
// 7. Workspace consistency
// ============================================================

describe('Run configuration workspace consistency', () => {
  it('matches the same committed workspace', () => {
    expect(
      matchesRunConfigurationWorkspace(
        catalog(),

        {
          projectId: PROJECT_ID,

          currentRevisionId: REVISION_ID,

          currentRevisionNumber: 5,
        },
      ),
    ).toBe(true)
  })

  it('detects a different current workspace revision', () => {
    expect(
      matchesRunConfigurationWorkspace(
        catalog(),

        {
          projectId: PROJECT_ID,

          currentRevisionId:
            OTHER_REVISION_ID,

          currentRevisionNumber: 6,
        },
      ),
    ).toBe(false)
  })

  it('rejects a different project scope', () => {
    expect(
      matchesRunConfigurationWorkspace(
        catalog(),

        {
          projectId: OTHER_PROJECT_ID,

          currentRevisionId: REVISION_ID,

          currentRevisionNumber: 5,
        },
      ),
    ).toBe(false)
  })

  it('matches projects without saved revisions', () => {
    expect(
      matchesRunConfigurationWorkspace(
        catalog({
          currentRevisionId: null,

          currentRevisionNumber: 0,

          items: [],
        }),

        {
          projectId: PROJECT_ID,

          currentRevisionId: null,

          currentRevisionNumber: 0,
        },
      ),
    ).toBe(true)
  })
})

// ============================================================
// 8. Compatibility projection
// ============================================================

describe('Run configuration presentation projection', () => {
  it('finds a persisted configuration by ID', () => {
    expect(
      findServerRunConfiguration(
        catalog(),

        CONFIGURATION_ID,
      ),
    ).toEqual(view())
  })

  it('returns null for unknown configurations', () => {
    expect(
      findServerRunConfiguration(
        catalog(),

        OTHER_CONFIGURATION_ID,
      ),
    ).toBeNull()
  })

  it('projects persisted configurations to existing execution settings', () => {
    expect(
      projectServerRunSettings(
        catalog(),

        CONFIGURATION_ID,
      ),
    ).toEqual({
      activeConfigurationId:
        CONFIGURATION_ID,

      configurations: [
        {
          id: CONFIGURATION_ID,

          name: 'Volatility research',

          entryPointFileId: 'signals',
        },
      ],
    })
  })

  it('does not fabricate a default configuration', () => {
    expect(
      projectServerRunSettings(
        catalog({
          items: [],
        }),

        null,
      ),
    ).toEqual({
      activeConfigurationId: null,

      configurations: [],
    })
  })

  it('clears a deleted active configuration selection', () => {
    expect(
      projectServerRunSettings(
        catalog(),

        OTHER_CONFIGURATION_ID,
      ).activeConfigurationId,
    ).toBeNull()
  })

  it('preserves configurations with broken entry points', () => {
    const original = catalog({
      items: [
        view({
          entryPoint: {
            status: 'missing',

            path: null,

            isAvailable: false,
          },
        }),
      ],
    })

    expect(
      projectServerRunSettings(
        original,

        CONFIGURATION_ID,
      ).configurations,
    ).toHaveLength(1)
  })

  it('does not alter complete persisted metadata', () => {
    const original = catalog()

    const before = structuredClone(original)

    const projected =
      projectServerRunSettings(
        original,

        CONFIGURATION_ID,
      )

    projected.configurations[0].name =
      'Changed presentation'

    expect(original)
      .toEqual(before)
  })
})

// ============================================================
// 9. HTTP transport
// ============================================================

describe('Run configuration HTTP catalog adapter', () => {
  it('retrieves configurations through the authenticated API', async () => {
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

    expect(api.listRunConfigurations)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        signal,
      )
  })

  it('retrieves a specific configuration', async () => {
    const {
      api,
      adapter,
    } = setup()

    const signal =
      new AbortController().signal

    expect(
      await adapter.get(
        PROJECT_ID,

        CONFIGURATION_ID,

        signal,
      ),
    ).toEqual(view())

    expect(api.getRunConfiguration)
      .toHaveBeenCalledWith(
        PROJECT_ID,

        CONFIGURATION_ID,

        signal,
      )
  })

  it('rejects invalid project identifiers before HTTP', async () => {
    const {
      api,
      adapter,
    } = setup()

    await expect(
      adapter.list('invalid'),
    ).rejects.toMatchObject({
      code:
        'INVALID_RUN_CONFIGURATION_REQUEST',
    })

    expect(api.listRunConfigurations)
      .not.toHaveBeenCalled()
  })

  it('rejects invalid configuration identifiers before HTTP', async () => {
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
        'INVALID_RUN_CONFIGURATION_REQUEST',
    })

    expect(api.getRunConfiguration)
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

      'The research project was not found.',
    )

    api.listRunConfigurations
      .mockRejectedValueOnce(error)

    await expect(
      adapter.list(PROJECT_ID),
    ).rejects.toBe(error)
  })

  it('preserves missing configuration errors', async () => {
    const {
      api,
      adapter,
    } = setup()

    const error = new ResearchApiError(
      404,

      'RUN_CONFIGURATION_NOT_FOUND',

      'The run configuration was not found.',
    )

    api.getRunConfiguration
      .mockRejectedValueOnce(error)

    await expect(
      adapter.get(
        PROJECT_ID,

        CONFIGURATION_ID,
      ),
    ).rejects.toBe(error)
  })

  it('rejects a malformed backend response', async () => {
    const {
      api,
      adapter,
    } = setup()

    api.listRunConfigurations
      .mockResolvedValueOnce({
        invalid: true,
      })

    await expect(
      adapter.list(PROJECT_ID),
    ).rejects.toMatchObject({
      code:
        'INVALID_RUN_CONFIGURATION_RESPONSE',
    })
  })

  it('does not automatically retry failed requests', async () => {
    const {
      api,
      adapter,
    } = setup()

    api.listRunConfigurations
      .mockRejectedValueOnce(
        new Error('Network unavailable'),
      )

    await expect(
      adapter.list(PROJECT_ID),
    ).rejects.toThrow(
      'Network unavailable',
    )

    expect(api.listRunConfigurations)
      .toHaveBeenCalledTimes(1)
  })
})

// ============================================================
// 10. Cancellation
// ============================================================

describe('Run configuration catalog cancellation', () => {
  it('does not load an already cancelled catalog', async () => {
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

    expect(api.listRunConfigurations)
      .not.toHaveBeenCalled()
  })

  it('does not retrieve cancelled configuration details', async () => {
    const {
      api,
      adapter,
    } = setup()

    const controller =
      new AbortController()

    controller.abort()

    await expect(
      adapter.get(
        PROJECT_ID,

        CONFIGURATION_ID,

        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })

    expect(api.getRunConfiguration)
      .not.toHaveBeenCalled()
  })

  it('ignores catalog responses arriving after cancellation', async () => {
    const {
      api,
      adapter,
    } = setup()

    const controller =
      new AbortController()

    api.listRunConfigurations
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

  it('ignores detail responses arriving after cancellation', async () => {
    const {
      api,
      adapter,
    } = setup()

    const controller =
      new AbortController()

    api.getRunConfiguration
      .mockImplementationOnce(async () => {
        controller.abort()

        return view()
      })

    await expect(
      adapter.get(
        PROJECT_ID,

        CONFIGURATION_ID,

        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })
  })
})
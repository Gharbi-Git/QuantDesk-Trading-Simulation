import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  parseExecutionParameters,
  validateExecutionParameters,
} from '../types/executionParameters'

import {
  createResearchRunConfigurationMutations,
  normalizeServerRunConfigurationDraft,
} from '../api/researchRunConfigurationMutations'

import type {
  CreateServerRunConfigurationRequest,
  ResearchRunConfigurationMutationTransport,
} from '../api/researchRunConfigurationMutations'

// ============================================================
// 1. Valid parameter documents
// ============================================================

describe('Execution parameter documents', () => {
  it('accepts an empty JSON object', () => {
    expect(
      parseExecutionParameters('{}'),
    ).toEqual({})
  })

  it('accepts quantitative research parameters', () => {
    expect(
      parseExecutionParameters(`
        {
          "lookback": 252,
          "confidence": 0.95,
          "simulations": 10000,
          "symbols": ["AAPL", "MSFT"],
          "risk": {
            "enabled": true,
            "limit": 0.05
          },
          "override": null
        }
      `),
    ).toEqual({
      lookback: 252,

      confidence: 0.95,

      simulations: 10000,

      symbols: ['AAPL', 'MSFT'],

      risk: {
        enabled: true,

        limit: 0.05,
      },

      override: null,
    })
  })

  it('accepts exact decimal strings', () => {
    expect(
      parseExecutionParameters(
        '{"price":"0.12345678901234567890"}',
      ),
    ).toEqual({
      price: '0.12345678901234567890',
    })
  })

  it('accepts nested arrays', () => {
    expect(
      parseExecutionParameters(
        '{"matrix":[[1,2],[3,4]]}',
      ),
    ).toEqual({
      matrix: [[1, 2], [3, 4]],
    })
  })

  it('accepts valid escaped Unicode', () => {
    expect(
      parseExecutionParameters(
        '{"text":"\\uD83D\\uDE00"}',
      ),
    ).toEqual({
      text: '😀',
    })
  })

  it('preserves prototype-related JSON keys safely', () => {
    const result =
      parseExecutionParameters(
        '{"__proto__":{"value":1}}',
      )

    expect(
      Object.getPrototypeOf(result),
    ).toBe(Object.prototype)

    expect(
      Object.hasOwn(result, '__proto__'),
    ).toBe(true)

    expect(result.__proto__)
      .toEqual({ value: 1 })
  })
})

// ============================================================
// 2. Invalid JSON syntax
// ============================================================

describe('Execution parameter syntax validation', () => {
  it.each([
    '',
    'null',
    '[]',
    'true',
    '123',
    '"text"',
    '{"x":}',
    '{"x":1,}',
    '{"x":[1,2,]}',
    '{"x":01}',
    '{"x":+1}',
    '{"x":NaN}',
    '{"x":Infinity}',
    '{"x":1}{}',
    '{"x":1 /* comment */}',
  ])(
    'rejects invalid parameter document %s',
    (text) => {
      expect(() =>
        parseExecutionParameters(text),
      ).toThrow()
    },
  )

  it('rejects duplicate root properties', () => {
    expect(() =>
      parseExecutionParameters(
        '{"lookback":20,"lookback":50}',
      ),
    ).toThrow('Duplicate parameter property')
  })

  it('rejects duplicate nested properties', () => {
    expect(() =>
      parseExecutionParameters(
        '{"risk":{"limit":1,"limit":2}}',
      ),
    ).toThrow('Duplicate parameter property')
  })

  it('rejects equivalent escaped duplicate names', () => {
    expect(() =>
      parseExecutionParameters(
        '{"x":1,"\\u0078":2}',
      ),
    ).toThrow('Duplicate parameter property')
  })

  it('allows case-sensitive distinct JSON properties', () => {
    expect(
      parseExecutionParameters(
        '{"Risk":1,"risk":2}',
      ),
    ).toEqual({
      Risk: 1,
      risk: 2,
    })
  })

  it('rejects an unpaired high surrogate', () => {
    expect(() =>
      parseExecutionParameters(
        '{"value":"\\uD800"}',
      ),
    ).toThrow('Invalid Unicode surrogate')
  })

  it('rejects an unpaired low surrogate', () => {
    expect(() =>
      parseExecutionParameters(
        '{"value":"\\uDC00"}',
      ),
    ).toThrow('Invalid Unicode surrogate')
  })
})

// ============================================================
// 3. QEC numeric validation
// ============================================================

describe('Execution parameter numeric validation', () => {
  it.each([
    ['0', 0],
    ['252', 252],
    ['-252', -252],
    ['0.95', 0.95],
    ['0.000001', 0.000001],
    ['1e-6', 0.000001],
    ['1.2500', 1.25],
    ['9007199254740991', Number.MAX_SAFE_INTEGER],
    ['-9007199254740991', -Number.MAX_SAFE_INTEGER],
  ])(
    'accepts a safely serialized number %s',
    (token, expected) => {
      expect(
        parseExecutionParameters(
          `{"value":${token}}`,
        ).value,
      ).toBe(expected)
    },
  )

  it.each([
    '9007199254740992',
    '-9007199254740992',
    '1e20',
  ])(
    'rejects numbers outside the QEC safe range',
    (token) => {
      expect(() =>
        parseExecutionParameters(
          `{"value":${token}}`,
        ),
      ).toThrow('safe numeric range')
    },
  )

  it.each([
    '0.10000000000000001',
    '0.123456789012345678901',
    '1e-400',
  ])(
    'rejects lossy numeric conversion',
    (token) => {
      expect(() =>
        parseExecutionParameters(
          `{"value":${token}}`,
        ),
      ).toThrow('lose decimal precision')
    },
  )

  it.each([
    '1e309',
    '-1e309',
  ])(
    'rejects non-finite numbers',
    (token) => {
      expect(() =>
        parseExecutionParameters(
          `{"value":${token}}`,
        ),
      ).toThrow('must be finite')
    },
  )

  it.each([
    '1.0',
    '2.00',
    '1e2',
    '0.0',
  ])(
    'rejects integer and float representation changes',
    (token) => {
      expect(() =>
        parseExecutionParameters(
          `{"value":${token}}`,
        ),
      ).toThrow('floating-point representation')
    },
  )

  it.each([
    '-0',
    '-0.0',
    '-0e1',
  ])(
    'rejects negative zero representation loss',
    (token) => {
      expect(() =>
        parseExecutionParameters(
          `{"value":${token}}`,
        ),
      ).toThrow('Negative zero')
    },
  )

  it('rejects excessively long numeric tokens', () => {
    expect(() =>
      parseExecutionParameters(
        `{"value":0.${'0'.repeat(130)}1}`,
      ),
    ).toThrow('numeric token exceeds')
  })
})

// ============================================================
// 4. Document limits
// ============================================================

describe('Execution parameter structural limits', () => {
  it('accepts 128 array elements', () => {
    const text = JSON.stringify({
      values: Array(128).fill(1),
    })

    expect(
      parseExecutionParameters(text).values,
    ).toHaveLength(128)
  })

  it('rejects 129 array elements', () => {
    const text = JSON.stringify({
      values: Array(129).fill(1),
    })

    expect(() =>
      parseExecutionParameters(text),
    ).toThrow('exceeds 128 items')
  })

  it('rejects 129 object properties', () => {
    const text = JSON.stringify(
      Object.fromEntries(
        Array.from(
          { length: 129 },

          (_, index) => [
            `p${index}`,
            index,
          ],
        ),
      ),
    )

    expect(() =>
      parseExecutionParameters(text),
    ).toThrow('exceeds 128 properties')
  })

  it('rejects excessive nesting', () => {
    let value: unknown = 1

    for (let index = 0; index < 17; index++) {
      value = {
        child: value,
      }
    }

    expect(() =>
      parseExecutionParameters(
        JSON.stringify(value),
      ),
    ).toThrow('maximum depth')
  })

  it('rejects excessive total value nodes', () => {
    const text = JSON.stringify({
      arrays: Array.from(
        { length: 17 },

        () => Array(128).fill(1),
      ),
    })

    expect(() =>
      parseExecutionParameters(text),
    ).toThrow('maximum node count')
  })

  it('enforces UTF-8 property name limits', () => {
    const text = JSON.stringify({
      ['é'.repeat(65)]: true,
    })

    expect(() =>
      parseExecutionParameters(text),
    ).toThrow('property name exceeds')
  })

  it('accepts strings exactly at their UTF-8 limit', () => {
    const text = JSON.stringify({
      value: 'é'.repeat(4096),
    })

    expect(
      validateExecutionParameters(text),
    ).toBeNull()
  })

  it('rejects oversized UTF-8 strings', () => {
    const text = JSON.stringify({
      value: 'é'.repeat(4097),
    })

    expect(() =>
      parseExecutionParameters(text),
    ).toThrow('Parameter string exceeds')
  })

  it('rejects oversized parameter documents', () => {
    const text = JSON.stringify({
      values: Array(9).fill('x'.repeat(8192)),
    })

    expect(() =>
      parseExecutionParameters(text),
    ).toThrow('document exceeds 64 KiB')
  })

  it('returns a validation message instead of throwing', () => {
    expect(
      validateExecutionParameters('invalid'),
    ).toEqual(expect.any(String))
  })

  it('returns null for valid parameters', () => {
    expect(
      validateExecutionParameters(
        '{"lookback":252}',
      ),
    ).toBeNull()
  })
})

// ============================================================
// 5. Mutation transport fixtures
// ============================================================

const PROJECT_ID =
  '11111111-1111-4111-8111-111111111111'

const CONFIGURATION_ID =
  '22222222-2222-4222-8222-222222222222'

const REVISION_ID =
  '33333333-3333-4333-8333-333333333333'

const TIMESTAMP =
  '2026-12-03T12:00:00Z'

function request(
  overrides:
    Partial<CreateServerRunConfigurationRequest> = {},
): CreateServerRunConfigurationRequest {
  return {
    name: 'Volatility research',

    entryPointFileId: 'signals',

    mode: 'research',

    environmentProfileId: null,

    resourceProfileId: null,

    expectedRevisionId: REVISION_ID,

    ...overrides,
  }
}

function response(version: number) {
  return {
    id: CONFIGURATION_ID,

    projectId: PROJECT_ID,

    name: 'Volatility research',

    entryPointFileId: 'signals',

    mode: 'research' as const,

    environmentProfileId: null,

    resourceProfileId: null,

    parameters: {
      lookback: 252,
    },

    version,

    createdAtUtc: TIMESTAMP,

    updatedAtUtc: TIMESTAMP,
  }
}

function setup() {
  const api = {
    createRunConfiguration:
      vi.fn<
        ResearchRunConfigurationMutationTransport[
          'createRunConfiguration'
        ]
      >(),

    updateRunConfiguration:
      vi.fn<
        ResearchRunConfigurationMutationTransport[
          'updateRunConfiguration'
        ]
      >(),

    deleteRunConfiguration:
      vi.fn<
        ResearchRunConfigurationMutationTransport[
          'deleteRunConfiguration'
        ]
      >(),
  }

  api.createRunConfiguration.mockResolvedValue(
    response(0),
  )

  api.updateRunConfiguration.mockResolvedValue(
    response(3),
  )

  const mutations =
    createResearchRunConfigurationMutations(api)

  return {
    api,
    mutations,
  }
}

// ============================================================
// 6. Parameter mutation serialization
// ============================================================

describe('Execution parameter mutation serialization', () => {
  it('retains explicitly supplied parameter JSON in a draft', () => {
    const normalized =
      normalizeServerRunConfigurationDraft(
        request({
          parametersJson:
            '{"lookback":252}',
        }),
      )

    expect(normalized.parametersJson)
      .toBe('{"lookback":252}')
  })

  it('does not add parameters to a metadata-only draft', () => {
    expect(
      normalizeServerRunConfigurationDraft(
        request(),
      ),
    ).not.toHaveProperty('parametersJson')
  })

  it('transmits parsed parameters when creating a configuration', async () => {
    const { api, mutations } = setup()

    await mutations.create(
      PROJECT_ID,

      request({
        parametersJson:
          '{"lookback":252}',
      }),
    )

    const body =
      api.createRunConfiguration.mock.calls[0][1]

    expect(body).toMatchObject({
      parameters: {
        lookback: 252,
      },
    })

    expect(body)
      .not.toHaveProperty('parametersJson')
  })

  it('omits parameters during a metadata-only update', async () => {
    const { api, mutations } = setup()

    await mutations.update(
      PROJECT_ID,

      CONFIGURATION_ID,

      {
        ...request(),

        expectedVersion: 2,
      },
    )

    const body =
      api.updateRunConfiguration.mock.calls[0][2]

    expect(body)
      .not.toHaveProperty('parameters')

    expect(body)
      .not.toHaveProperty('parametersJson')
  })

  it('transmits an explicit empty object to clear parameters', async () => {
    const { api, mutations } = setup()

    api.updateRunConfiguration.mockResolvedValueOnce({
      ...response(3),

      parameters: {},
    })

    await mutations.update(
      PROJECT_ID,

      CONFIGURATION_ID,

      {
        ...request({
          parametersJson: '{}',
        }),

        expectedVersion: 2,
      },
    )

    const body =
      api.updateRunConfiguration.mock.calls[0][2]

    expect(body)
      .toHaveProperty('parameters', {})

    expect(body)
      .not.toHaveProperty('parametersJson')
  })

  it('transmits replacement parameters during update', async () => {
    const { api, mutations } = setup()

    await mutations.update(
      PROJECT_ID,

      CONFIGURATION_ID,

      {
        ...request({
          parametersJson:
            '{"lookback":252}',
        }),

        expectedVersion: 2,
      },
    )

    expect(
      api.updateRunConfiguration.mock.calls[0][2],
    ).toMatchObject({
      expectedVersion: 2,

      expectedRevisionId: REVISION_ID,

      parameters: {
        lookback: 252,
      },
    })
  })

  it('rejects invalid parameters before sending a mutation', async () => {
    const { api, mutations } = setup()

    await expect(
      mutations.create(
        PROJECT_ID,

        request({
          parametersJson:
            '{"x":1,"x":2}',
        }),
      ),
    ).rejects.toMatchObject({
      code:
        'INVALID_RUN_CONFIGURATION_REQUEST',
    })

    expect(api.createRunConfiguration)
      .not.toHaveBeenCalled()
  })
})
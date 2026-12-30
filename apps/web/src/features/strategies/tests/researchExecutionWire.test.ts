
import {
  describe,
  expect,
  it,
  vi,
} from 'vitest'

import {
  parseQecJson,
  readQecResponse,
  QecWireError,
  QEC_MAX_RESULT_BYTES,
} from '../api/researchExecutionWire'

import {
  createResearchExecutionApiClient,
} from '../api/researchExecutionApi'

import type {
  ExecutionEventPage,
  ExecutionResult,
  FailedExecutionResult,
} from '../api/researchExecutionEvidence'

// ============================================================
// 1. Test helpers
// ============================================================

const EXECUTION_ID =
  'abcdefab-abcd-4abc-8abc-abcdefabcdef'

const RESULT_ID =
  '44444444-4444-4444-8444-444444444444'

const NOW =
  '2026-12-14T12:00:00Z'

const encoder = new TextEncoder()

function expectWireFailure(
  action: () => unknown,
  code: string,
): void {
  try {
    action()
  } catch (error) {
    expect(error).toBeInstanceOf(QecWireError)

    expect(error).toMatchObject({
      code,
    })

    return
  }

  throw new Error(
    `Expected QEC wire failure: ${code}`,
  )
}

function json(
  value: unknown,
  status = 200,
): Response {
  return rawJson(
    JSON.stringify(value),
    status,
  )
}

function rawJson(
  value: string,
  status = 200,
): Response {
  return new Response(
    value,
    {
      status,
      headers: {
        'Content-Type': 'application/json',
      },
    },
  )
}

function streamResponse(
  ...chunks: Uint8Array[]
): Response {
  const stream =
    new ReadableStream<Uint8Array>({
      start(controller) {
        for (const chunk of chunks) {
          controller.enqueue(chunk)
        }

        controller.close()
      },
    })

  return new Response(stream, {
    headers: {
      'Content-Type': 'application/json',
    },
  })
}

function setup() {
  const fetchMock = vi.fn<typeof fetch>()

  return {
    fetchMock,

    client:
      createResearchExecutionApiClient(
        fetchMock,
      ),
  }
}

// ============================================================
// 2. Authoritative repository fixtures
// ============================================================

const fixtures = import.meta.glob<string>(
  [
    '../../../../../../contracts/fixtures/executions/research/valid/b-event-*.json',

    '../../../../../../contracts/fixtures/executions/research/valid/b-page*.json',

    '../../../../../../contracts/fixtures/executions/research/valid/b-result-*.json',
  ],

  {
    eager: true,
    query: '?raw',
    import: 'default',
  },
)

function loadFixture<T>(
  name: string,
): T {
  const matches =
    Object.entries(fixtures).filter(
      ([path]) =>
        path.endsWith(`/${name}`),
    )

  if (matches.length !== 1) {
    throw new Error(
      `Expected exactly one fixture: ${name}`,
    )
  }

  return JSON.parse(matches[0][1]) as T
}

function createResult():
  ExecutionResult {
  return {
    ...loadFixture<ExecutionResult>(
      'b-result-script.json',
    ),

    executionId: EXECUTION_ID,

    resultId: RESULT_ID,
  }
}

function createPage():
  ExecutionEventPage {
  const original =
    loadFixture<ExecutionEventPage>(
      'b-page.json',
    )

  return {
    ...original,

    executionId: EXECUTION_ID,

    events: original.events.map(event => ({
      ...event,

      executionId: EXECUTION_ID,
    })),
  }
}

// ============================================================
// 3. Accepted numerical tokens
// ============================================================

describe('QEC accepted numeric wire values', () => {
  const cases: Array<[string, unknown]> = [
    [
      '9007199254740991',
      Number.MAX_SAFE_INTEGER,
    ],

    [
      '-9007199254740991',
      -Number.MAX_SAFE_INTEGER,
    ],

    ['0.1', 0.1],

    ['1.25e-6', 0.00000125],

    ['5e-324', 5e-324],

    ['0.100', 0.1],

    ['1.0', 1],

    ['-0.0', -0],

    ['1e+3', 1000],

    [
      '"9007199254740993.00001"',
      '9007199254740993.00001',
    ],
  ]

  it.each(cases)(
    'preserves %s',

    (source, expected) => {
      expect(
        parseQecJson(source),
      ).toEqual(expected)
    },
  )
})

// ============================================================
// 4. Rejected numerical and structural tokens
// ============================================================

describe('QEC rejected wire values', () => {
  const cases: Array<[string, string]> = [
    [
      '9007199254740992',
      'NUMBER_RANGE',
    ],

    [
      '-9007199254740993',
      'NUMBER_RANGE',
    ],

    [
      '9.007199254740993e15',
      'NUMBER_RANGE',
    ],

    [
      '0.10000000000000001',
      'NUMBER_PRECISION',
    ],

    [
      '1e-400',
      'NUMBER_PRECISION',
    ],

    [
      '1e400',
      'NUMBER_RANGE',
    ],

    [
      'NaN',
      'NONFINITE_NUMBER',
    ],

    [
      'Infinity',
      'NONFINITE_NUMBER',
    ],

    [
      '-Infinity',
      'NONFINITE_NUMBER',
    ],

    [
      '{"x":1,"x":2}',
      'DUPLICATE_KEY',
    ],

    [
      String.raw`{"x":1,"\u0078":2}`,
      'DUPLICATE_KEY',
    ],

    [
      '{"nested":{"x":1,"x":2}}',
      'DUPLICATE_KEY',
    ],

    [
      String.raw`"\ud800"`,
      'INVALID_UNICODE',
    ],

    [
      String.raw`{"\udfff":0}`,
      'INVALID_UNICODE',
    ],

    [
      `0.${'0'.repeat(127)}1`,
      'NUMBER_TOKEN_LIMIT',
    ],

    [
      '{"x":1,}',
      'INVALID_JSON',
    ],

    [
      '[1,2,]',
      'INVALID_JSON',
    ],

    [
      '{"x":1} trailing',
      'INVALID_JSON',
    ],

    [
      '01',
      'INVALID_JSON',
    ],
  ]

  it.each(cases)(
    'rejects %s',

    (source, code) => {
      expectWireFailure(
        () => parseQecJson(source),
        code,
      )
    },
  )
})

// ============================================================
// 5. Bounded JSON structure
// ============================================================

describe('QEC JSON structure and limits', () => {
  it('allows identical property names in different objects', () => {
    expect(
      parseQecJson(
        '{"first":{"x":1},"second":{"x":2}}',
      ),
    ).toEqual({
      first: { x: 1 },
      second: { x: 2 },
    })
  })

  it('preserves valid Unicode surrogate pairs', () => {
    expect(
      parseQecJson(
        String.raw`"\ud83d\udc0d"`,
      ),
    ).toBe('🐍')
  })

  it('enforces encoded UTF-8 byte limits', () => {
    expect(
      parseQecJson('"é"', 4),
    ).toBe('é')

    expectWireFailure(
      () => parseQecJson('"é"', 3),

      'WIRE_BYTES',
    )
  })

  it('rejects excessive nesting before materialization', () => {
    const source =
      '['.repeat(65)
      + '0'
      + ']'.repeat(65)

    expectWireFailure(
      () => parseQecJson(source),

      'JSON_DEPTH_LIMIT',
    )
  })

  it('rejects excessive JSON value nodes', () => {
    const source =
      '['
      + new Array(250_000)
        .fill('0')
        .join(',')
      + ']'

    expectWireFailure(
      () => parseQecJson(source),

      'JSON_NODE_LIMIT',
    )
  })
})

// ============================================================
// 6. Bounded HTTP body reading
// ============================================================

describe('QEC HTTP wire decoding', () => {
  it('decodes UTF-8 characters split across chunks', async () => {
    const bytes =
      encoder.encode('"🐍"')

    const response = streamResponse(
      bytes.slice(0, 2),

      bytes.slice(2, 4),

      bytes.slice(4),
    )

    await expect(
      readQecResponse(response),
    ).resolves.toBe('🐍')
  })

  it('rejects malformed UTF-8', async () => {
    const response = streamResponse(
      new Uint8Array([
        0x22,
        0xff,
        0x22,
      ]),
    )

    await expect(
      readQecResponse(response),
    ).rejects.toMatchObject({
      code: 'INVALID_JSON',
    })
  })

  it('enforces cumulative response byte limits', async () => {
    const response = streamResponse(
      encoder.encode('"abc'),

      encoder.encode('def"'),
    )

    await expect(
      readQecResponse(response, 7),
    ).rejects.toMatchObject({
      code: 'WIRE_BYTES',
    })
  })

  it('preserves aborted HTTP operations', async () => {
    const controller =
      new AbortController()

    controller.abort()

    await expect(
      readQecResponse(
        rawJson('{}'),

        1024,

        controller.signal,
      ),
    ).rejects.toMatchObject({
      name: 'AbortError',
    })
  })

  it('rejects a UTF-8 byte order mark', async () => {
    const response = streamResponse(
      new Uint8Array([
        0xef,
        0xbb,
        0xbf,
        0x7b,
        0x7d,
      ]),
    )

    await expect(
      readQecResponse(response),
    ).rejects.toMatchObject({
      code: 'INVALID_JSON',
    })
  })
})

// ============================================================
// 7. Repository wire compatibility
// ============================================================

describe('QEC repository wire compatibility', () => {
  it('preserves all 16 valid public evidence fixtures', () => {
    const sources =
      Object.values(fixtures)

    expect(sources).toHaveLength(16)

    for (const source of sources) {
      expect(
        parseQecJson(source),
      ).toEqual(
        JSON.parse(source),
      )
    }
  })
})

// ============================================================
// 8. Complete typed API integration
// ============================================================

describe('Validated execution API integration', () => {
  it('returns a fully validated terminal result', async () => {
    const { client, fetchMock } = setup()

    const expected = createResult()

    fetchMock.mockResolvedValueOnce(
      json(expected),
    )

    // GUID path inputs are case-insensitive.
    // The API emits the canonical lowercase form.

    const result =
      await client.getExecutionResult(
        EXECUTION_ID.toUpperCase(),
      )

    expect(result).toEqual(expected)

    expect(result.state).toBe('SUCCEEDED')

    expect(result.process.launched).toBe(true)

    expect(
      result.reproducibility.source.entryPointPath,
    ).toBe('src/pricing.py')
  })

  it('returns a validated ordered event page', async () => {
    const { client, fetchMock } = setup()

    const expected = createPage()

    fetchMock.mockResolvedValueOnce(
      json(expected),
    )

    const page =
      await client.getExecutionEvents(
        EXECUTION_ID,
        {
          afterSequence: 1,

          limit: 20,
        },
      )

    expect(page).toEqual(expected)

    expect(
      page.events.map(
        event => event.eventSequence,
      ),
    ).toEqual([2, 3])

    expect(page.nextAfterSequence).toBe(3)

    expect(page.hasMore).toBe(true)
  })

  it('rejects structurally incomplete terminal results', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      json({
        contractVersion: '1.0',

        executionId: EXECUTION_ID,

        state: 'SUCCEEDED',
      }),
    )

    await expect(
      client.getExecutionResult(
        EXECUTION_ID,
      ),
    ).rejects.toMatchObject({
      status: 200,

      code: 'INVALID_EXECUTION_EVIDENCE',
    })
  })

  it('rejects event pages containing sequence gaps', async () => {
    const { client, fetchMock } = setup()

    const page = createPage()

    fetchMock.mockResolvedValueOnce(
      json({
        ...page,

        events: [
          page.events[0],

          {
            ...page.events[1],

            eventSequence: 4,
          },
        ],
      }),
    )

    await expect(
      client.getExecutionEvents(
        EXECUTION_ID,
        {
          afterSequence: 1,
        },
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_EXECUTION_EVIDENCE',
    })
  })

  it('rejects duplicate keys before evidence validation', async () => {
    const { client, fetchMock } = setup()

    const duplicate = (
      '{"contractVersion":"1.0",'
      + `"executionId":"${EXECUTION_ID}",`
      + '"state":"FAILED",'
      + '"state":"SUCCEEDED"}'
    )

    fetchMock.mockResolvedValueOnce(
      rawJson(duplicate),
    )

    await expect(
      client.getExecutionResult(
        EXECUTION_ID,
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_QEC_WIRE',

      cause: {
        code: 'DUPLICATE_KEY',
      },
    })
  })

  it('rejects lossy numbers before lifecycle decoding', async () => {
    const { client, fetchMock } = setup()

    const source = (
      '{"contractVersion":"1.0",'
      + `"executionId":"${EXECUTION_ID}",`
      + '"state":"QUEUED",'
      + `"submittedAt":"${NOW}",`
      + `"stateChangedAt":"${NOW}",`
      + '"stateRevision":1.00000000000000001,'
      + '"latestEventSequence":1}'
    )

    fetchMock.mockResolvedValueOnce(
      rawJson(source),
    )

    await expect(
      client.getExecutionStatus(
        EXECUTION_ID,
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_QEC_WIRE',

      cause: {
        code: 'NUMBER_PRECISION',
      },
    })
  })

  it('enforces the terminal result wire byte ceiling', async () => {
    const { client, fetchMock } = setup()

    const oversized =
      ' '.repeat(QEC_MAX_RESULT_BYTES)
      + '{}'

    fetchMock.mockResolvedValueOnce(
      rawJson(oversized),
    )

    await expect(
      client.getExecutionResult(
        EXECUTION_ID,
      ),
    ).rejects.toMatchObject({
      code: 'INVALID_QEC_WIRE',

      cause: {
        code: 'WIRE_BYTES',
      },
    })
  })

  it('preserves uncertain native process launch through HTTP', async () => {
    const { client, fetchMock } = setup()

    const original =
      loadFixture<FailedExecutionResult>(
        'b-result-failed.json',
      )

    const expected: FailedExecutionResult = {
      ...original,

      executionId: EXECUTION_ID,

      resultId: RESULT_ID,

      process: {
        launched: null,

        launchStatus: 'UNKNOWN',
      },

      output: {
        status: 'UNAVAILABLE',

        reason: 'COLLECTION_FAILED',

        stdout: {
          capturedBytes: 0,
        },

        stderr: {
          capturedBytes: 0,
        },
      },

      diagnostics: [],

      resourceUsage: {},

      stopReason: 'INFRASTRUCTURE_FAILURE',

      error: {
        code: 'INFRASTRUCTURE_FAILURE',

        message:
          'Recovered execution with unknown launch.',

        retryable: false,
      },
    }

    fetchMock.mockResolvedValueOnce(
      json(expected),
    )

    const result =
      await client.getExecutionResult(
        EXECUTION_ID,
      )

    expect(result.state).toBe('FAILED')

    expect(result.process.launched).toBeNull()

    expect(result.process.launchStatus).toBe(
      'UNKNOWN',
    )

    expect(result.resourceUsage).toEqual({})

    expect(result.output.status).toBe(
      'UNAVAILABLE',
    )
  })

  it('does not trust malformed structured HTTP errors', async () => {
    const { client, fetchMock } = setup()

    fetchMock.mockResolvedValueOnce(
      rawJson(
        '{"contractVersion":"1.0",'
        + '"error":{"code":"RESULT_NOT_READY",'
        + '"code":"REVISION_CONFLICT",'
        + '"message":"Invalid error",'
        + '"retryable":false}}',

        409,
      ),
    )

    await expect(
      client.getExecutionResult(
        EXECUTION_ID,
      ),
    ).rejects.toMatchObject({
      status: 409,

      code: 'CONFLICT',
    })
  })
})


import {
  describe,
  expect,
  it,
} from 'vitest'

import {
  decodeExecutionEvent,
  decodeExecutionEventPage,
  decodeExecutionResult,
  ExecutionEvidenceValidationError,
} from '../api/researchExecutionValidation'

import type {
  ExecutionEventPage,
  ExecutionResult,
  FailedExecutionResult,
} from '../api/researchExecutionEvidence'

// ============================================================
// 1. Authoritative repository fixtures
// ============================================================

const EXECUTION_ID = 'execution-001'

const rawFixtures = import.meta.glob<string>(
  [
    '../../../../../../contracts/fixtures/executions/research/valid/b-event-*.json',

    '../../../../../../contracts/fixtures/executions/research/valid/b-page*.json',

    '../../../../../../contracts/fixtures/executions/research/valid/b-result-*.json',

    '../../../../../../contracts/fixtures/executions/research/invalid/b-event-*.json',

    '../../../../../../contracts/fixtures/executions/research/invalid/b-page*.json',

    '../../../../../../contracts/fixtures/executions/research/invalid/b-result-*.json',
  ],

  {
    eager: true,
    query: '?raw',
    import: 'default',
  },
)

function loadFixture(
  name: string,
): unknown {
  const matches = Object.entries(rawFixtures)
    .filter(([path]) =>
      path.endsWith(`/${name}`),
    )

  if (matches.length !== 1) {
    throw new Error(
      `Expected exactly one fixture: ${name}`,
    )
  }

  const value: unknown = JSON.parse(
    matches[0][1],
  )

  return value
}

function decodeFixture(
  name: string,
  value: unknown,
): unknown {
  if (name.startsWith('b-event-')) {
    return decodeExecutionEvent(value)
  }

  if (name.startsWith('b-page')) {
    const after =
      name === 'b-page.json'
        ? 1
        : name === 'b-page-empty.json'
          ? 8
          : 0

    return decodeExecutionEventPage(
      value,
      EXECUTION_ID,
      after,
    )
  }

  if (name.startsWith('b-result-')) {
    return decodeExecutionResult(
      value,
      EXECUTION_ID,
    )
  }

  throw new Error(
    `Unsupported fixture: ${name}`,
  )
}

function validPage(): ExecutionEventPage {
  return decodeExecutionEventPage(
    loadFixture('b-page.json'),
    EXECUTION_ID,
    1,
  )
}

function validResult(
  name = 'b-result-script.json',
): ExecutionResult {
  return decodeExecutionResult(
    loadFixture(name),
    EXECUTION_ID,
  )
}

function richResult(): ExecutionResult {
  return validResult('b-result-rich.json')
}

function unknownLaunchResult():
  FailedExecutionResult {
  return {
    ...validResult('b-result-failed.json'),

    state: 'FAILED',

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
}

// ============================================================
// 2. Repository fixture acceptance
// ============================================================

describe('Authoritative QEC repository fixtures', () => {
  it('loads all 44 public evidence fixtures', () => {
    const paths = Object.keys(rawFixtures)

    expect(paths).toHaveLength(44)

    expect(
      paths.filter(path =>
        path.includes('/valid/'),
      ),
    ).toHaveLength(16)

    expect(
      paths.filter(path =>
        path.includes('/invalid/'),
      ),
    ).toHaveLength(28)
  })

  for (
    const [path, source]
    of Object.entries(rawFixtures)
  ) {
    const name = path.split('/').at(-1)!

    const expectedValid =
      path.includes('/valid/')

    it(
      `${expectedValid ? 'accepts' : 'rejects'} ${name}`,

      () => {
        const value: unknown =
          JSON.parse(source)

        if (expectedValid) {
          expect(
            decodeFixture(name, value),
          ).toEqual(value)
        } else {
          expect(() =>
            decodeFixture(name, value),
          ).toThrow(
            ExecutionEvidenceValidationError,
          )
        }
      },
    )
  }
})

// ============================================================
// 3. Event pagination semantics
// ============================================================

describe('Execution event-page semantics', () => {
  const invalidPages: Array<[
    string,
    (page: ExecutionEventPage) => unknown,
  ]> = [
    [
      'rejects gaps in event sequences',

      page => ({
        ...page,

        events: [
          page.events[0],

          {
            ...page.events[1],

            eventSequence: 4,
          },
        ],
      }),
    ],

    [
      'rejects duplicate event sequences',

      page => ({
        ...page,

        events: [
          page.events[0],

          {
            ...page.events[1],

            eventSequence:
              page.events[0].eventSequence,
          },
        ],
      }),
    ],

    [
      'rejects events from another execution',

      page => ({
        ...page,

        events: [
          page.events[0],

          {
            ...page.events[1],

            executionId: 'different-execution',
          },
        ],
      }),
    ],

    [
      'rejects an incorrect next cursor',

      page => ({
        ...page,

        nextAfterSequence: 7,
      }),
    ],

    [
      'rejects an incorrect hasMore indicator',

      page => ({
        ...page,

        hasMore: false,
      }),
    ],

    [
      'rejects empty pages with remaining events',

      page => ({
        ...page,

        events: [],

        nextAfterSequence: 1,

        hasMore: true,
      }),
    ],
  ]

  for (const [name, mutate] of invalidPages) {
    it(name, () => {
      const invalid = mutate(validPage())

      expect(() =>
        decodeExecutionEventPage(
          invalid,
          EXECUTION_ID,
          1,
        ),
      ).toThrow(
        ExecutionEvidenceValidationError,
      )
    })
  }

  it('rejects a cursor before available event history', () => {
    const page = validPage()

    expect(() =>
      decodeExecutionEventPage(
        {
          ...page,

          earliestAvailableSequence: 3,
        },

        EXECUTION_ID,

        1,
      ),
    ).toThrow(
      ExecutionEvidenceValidationError,
    )
  })

  it('rejects pages exceeding the requested limit', () => {
    expect(() =>
      decodeExecutionEventPage(
        validPage(),

        EXECUTION_ID,

        1,

        1,
      ),
    ).toThrow(
      ExecutionEvidenceValidationError,
    )
  })
})

// ============================================================
// 4. Unknown-launch evidence
// ============================================================

describe('Unknown-launch terminal evidence', () => {
  it('preserves valid unknown-launch recovery', () => {
    const original =
      unknownLaunchResult()

    const result =
      decodeExecutionResult(
        original,

        EXECUTION_ID,
      )

    expect(result.process.launched).toBeNull()

    expect(
      result.process.launchStatus,
    ).toBe('UNKNOWN')

    expect(result.resourceUsage).toEqual({})

    expect(result.output.status).toBe(
      'UNAVAILABLE',
    )

    expect(result).toEqual(original)
  })

  const invalidUnknownResults: Array<[
    string,

    (
      result: FailedExecutionResult,
    ) => unknown,
  ]> = [
    [
      'rejects fabricated process-start evidence',

      result => ({
        ...result,

        process: {
          ...result.process,

          startedAt: result.submittedAt,
        },
      }),
    ],

    [
      'rejects fabricated native resource usage',

      result => ({
        ...result,

        resourceUsage: {
          wallTimeMs: 1000,
        },
      }),
    ],

    [
      'rejects fabricated captured output',

      result => ({
        ...result,

        output: {
          ...result.output,

          stdout: {
            capturedBytes: 1,
          },
        },
      }),
    ],

    [
      'rejects successful settlement with unknown launch',

      result => {
        const {
          error: _error,

          stopReason: _stopReason,

          ...remaining
        } = result

        return {
          ...remaining,

          state: 'SUCCEEDED',
        }
      },
    ],
  ]

  for (
    const [name, mutate]
    of invalidUnknownResults
  ) {
    it(name, () => {
      expect(() =>
        decodeExecutionResult(
          mutate(unknownLaunchResult()),

          EXECUTION_ID,
        ),
      ).toThrow(
        ExecutionEvidenceValidationError,
      )
    })
  }
})

// ============================================================
// 5. Terminal result semantics
// ============================================================

describe('Execution result semantic validation', () => {
  const invalidResults: Array<[
    string,

    (
      result: ExecutionResult,
    ) => unknown,
  ]> = [
    [
      'rejects output exceeding the accepted budget',

      result => ({
        ...result,

        output: {
          ...result.output,

          stdout: {
            capturedBytes:
              result.reproducibility
                .resources
                .limits
                .maxOutputBytes + 1,
          },
        },
      }),
    ],

    [
      'rejects reversed execution timestamps',

      result => ({
        ...result,

        completedAt:
          '2026-11-29T17:00:00Z',
      }),
    ],

    [
      'preserves timestamp ordering below millisecond precision',

      result => ({
        ...result,

        submittedAt:
          '2026-11-30T17:00:03.000900Z',

        completedAt:
          '2026-11-30T17:00:03.000100Z',
      }),
    ],

    [
      'rejects duplicate metric identifiers',

      result => ({
        ...result,

        structuredResults: {
          ...result.structuredResults,

          metrics: [
            result.structuredResults.metrics[0],

            {
              ...result.structuredResults.metrics[0],
            },
          ],
        },
      }),
    ],

    [
      'rejects orphaned table artifact references',

      result => ({
        ...result,

        structuredResults: {
          ...result.structuredResults,

          tables: [
            {
              ...result.structuredResults.tables[0],

              artifactId:
                'missing-artifact',
            },
          ],
        },
      }),
    ],

    [
      'rejects inconsistent monetary units',

      result => ({
        ...result,

        structuredResults: {
          ...result.structuredResults,

          metrics: [
            {
              ...result.structuredResults.metrics[0],

              currency: 'EUR',

              unit: 'USD',
            },
          ],
        },
      }),
    ],

    [
      'rejects conflicting artifact paths',

      result => ({
        ...result,

        artifacts: {
          ...result.artifacts,

          entries: [
            result.artifacts.entries[0],

            {
              ...result.artifacts.entries[1],

              relativePath:
                `${result.artifacts.entries[0].relativePath}/child.png`,
            },
          ],
        },
      }),
    ],
  ]

  for (const [name, mutate] of invalidResults) {
    it(name, () => {
      expect(() =>
        decodeExecutionResult(
          mutate(richResult()),

          EXECUTION_ID,
        ),
      ).toThrow(
        ExecutionEvidenceValidationError,
      )
    })
  }

  it('preserves high-precision decimal strings', () => {
    const original = richResult()

    const decimal =
      '1234567890.123456789'

    const result =
      decodeExecutionResult(
        {
          ...original,

          structuredResults: {
            ...original.structuredResults,

            metrics: [
              {
                ...original.structuredResults.metrics[0],

                value: decimal,
              },
            ],
          },
        },

        EXECUTION_ID,
      )

    expect(
      result.structuredResults.metrics[0].value,
    ).toBe(decimal)

    expect(
      typeof result.structuredResults.metrics[0].value,
    ).toBe('string')
  })
})

// ============================================================
// 6. JSON and UTF-8 integrity
// ============================================================

describe('Execution evidence integrity', () => {
  it('rejects unsafe numeric counters', () => {
    const page = validPage()

    expect(() =>
      decodeExecutionEventPage(
        {
          ...page,

          latestSequence:
            Number.MAX_SAFE_INTEGER + 1,
        },

        EXECUTION_ID,

        1,
      ),
    ).toThrow(
      ExecutionEvidenceValidationError,
    )
  })

  it('rejects unpaired Unicode surrogates', () => {
    const event = decodeExecutionEvent(
      loadFixture('b-event-stdout.json'),
    )

    expect(() =>
      decodeExecutionEvent({
        ...event,

        payload: {
          text: '\ud800',
        },
      }),
    ).toThrow(
      ExecutionEvidenceValidationError,
    )
  })

  it('enforces UTF-8 byte limits rather than character counts alone', () => {
    const event = decodeExecutionEvent(
      loadFixture('b-event-stdout.json'),
    )

    expect(() =>
      decodeExecutionEvent({
        ...event,

        payload: {
          text: 'é'.repeat(9000),
        },
      }),
    ).toThrow(
      ExecutionEvidenceValidationError,
    )
  })
})

describe('Native project publication receipt', () => {
  const digest = 'sha256:' + 'a'.repeat(64)
  it('accepts a published revision bound to the admitted working directory', () => {
    const base = validResult()
    const value = {
      ...base,
      reproducibility: {...base.reproducibility, workingDirectory: 'data',
        resources: {...base.reproducibility.resources, policyVersion: 'mvp-003'}},
      workspacePublication:{status:'PUBLISHED', workingDirectory:'data', revisionId: 'revision-002', captureDigest:digest},
    }
    expect(decodeExecutionResult(value, EXECUTION_ID).workspacePublication).toEqual(value.workspacePublication)
  })
  it('rejects a publication under legacy policy or mismatched directory', () => {
    const base = validResult()
    expect(() => decodeExecutionResult({...base,
      workspacePublication:{status:'PUBLISHED', workingDirectory:'data', revisionId:'revision-002',captureDigest:digest}}, EXECUTION_ID)).toThrow(ExecutionEvidenceValidationError)
  })
  it('rejects a publication without its immutable capture digest', () => {
    const base = validResult()
    expect(() => decodeExecutionResult({...base,
      reproducibility:{...base.reproducibility, workingDirectory:'', resources:{...base.reproducibility.resources,policyVersion:'mvp-003'}},
      workspacePublication:{status:'PUBLISHED',workingDirectory:'',revisionId:'revision-002'}},EXECUTION_ID)).toThrow(ExecutionEvidenceValidationError)
  })
})

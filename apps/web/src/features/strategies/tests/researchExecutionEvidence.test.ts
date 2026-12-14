
import {
  describe,
  expect,
  expectTypeOf,
  it,
} from 'vitest'

import {
  EXECUTION_EVENT_TYPES,
  isExecutionEventType,
  isExecutionLogEvent,
  classifyExecutionLaunch,
  isExecutionOutputAvailable,
  isExecutionOutputComplete,
  isValidExecutionEventCursor,
} from '../api/researchExecutionEvidence'

import type {
  ExecutionEvent,
  ExecutionEventEnvelope,
  ExecutionEventPage,
  ExecutionEventOf,
  ExecutionStateChangedPayload,
  ExecutionCompletedPayload,
  ExecutionProcessEvidence,
  ExecutionUnknownLaunchProcess,
  ExecutionOutputEvidence,
  ExecutionMetric,
  ExecutionResult,
  ExecutionResultBase,
  ExecutionReproducibility,
  ExecutionArtifactAvailability,
} from '../api/researchExecutionEvidence'

const NOW = '2026-12-14T12:00:00Z'
const COMPLETED = '2026-12-14T12:00:01Z'

const EXECUTION_ID = 'execution-001'
const RESULT_ID = 'result-001'

const ENVELOPE: ExecutionEventEnvelope = {
  contractVersion: '1.0',
  executionId: EXECUTION_ID,
  eventSequence: 1,
  occurredAt: NOW,
}

function createReproducibility():
  ExecutionReproducibility {
  return {
    mode: 'SCRIPT',

    source: {
      projectId: 'project-001',
      revisionId: 'revision-012',
      snapshotId: 'snapshot-001',
      entryPointFileId: 'file-003',
      archiveDigest: `sha256:${'a'.repeat(64)}`,
      entryPointPath: 'src/pricing.py',
    },

    environment: {
      profileId: 'python-default',
      environmentId: 'python-base',
      version: 'environment-001',
      digest: `sha256:${'b'.repeat(64)}`,
      pythonVersion: '3.11.0',
    },

    resources: {
      profileId: 'standard',
      policyVersion: 'mvp-001',

      limits: {
        cpuMillicores: 1000,
        memoryBytes: 1073741824,
        wallTimeMs: 60000,
        maxProcesses: 32,
        writableBytes: 268435456,
        maxWritableFiles: 1024,
        maxOutputBytes: 1048576,
        maxDatasetBytes: 0,
        maxDatasetCount: 0,
        maxArtifactBytes: 0,
        maxArtifactFileBytes: 0,
        maxArtifactCount: 0,
      },
    },

    parameters: {},
    datasets: [],
  }
}

function createResultBase():
  ExecutionResultBase {
  return {
    contractVersion: '1.0',
    executionId: EXECUTION_ID,
    resultId: RESULT_ID,

    submittedAt: NOW,
    completedAt: COMPLETED,

    output: {
      status: 'COMPLETE',
      stdout: {
        capturedBytes: 6,
      },
      stderr: {
        capturedBytes: 0,
      },
    },

    diagnostics: [],

    structuredResults: {
      status: 'DISABLED',
      metrics: [],
      tables: [],
      charts: [],
    },

    artifacts: {
      status: 'DISABLED',
      entries: [],
    },

    resourceUsage: {
      wallTimeMs: 1000,
    },

    reproducibility: createReproducibility(),
  }
}

// ============================================================
// Event contracts
// ============================================================

describe('Public execution event contracts', () => {
  it('recognizes all eight QEC event types', () => {
    expect(EXECUTION_EVENT_TYPES).toHaveLength(8)

    for (const type of EXECUTION_EVENT_TYPES) {
      expect(isExecutionEventType(type)).toBe(true)
    }
  })

  it('rejects unsupported event types', () => {
    for (const type of [
      'STARTED',
      'COMPLETED',
      'WORKER_CLAIMED',
      'stdout',
      '',
      null,
      undefined,
      12,
      {},
    ]) {
      expect(isExecutionEventType(type)).toBe(false)
    }
  })

  it('preserves stdout text exactly', () => {
    const event: ExecutionEvent = {
      ...ENVELOPE,
      type: 'STDOUT',
      payload: {
        text: 'hello\n  2.0\n',
      },
    }

    expect(isExecutionLogEvent(event)).toBe(true)

    if (!isExecutionLogEvent(event)) {
      throw new Error('Expected a log event')
    }

    expect(event.payload.text).toBe('hello\n  2.0\n')
  })

  it('preserves stderr independently of stdout', () => {
    const event: ExecutionEvent = {
      ...ENVELOPE,
      type: 'STDERR',
      payload: {
        text: 'ValueError: Invalid value\n',
      },
    }

    expect(isExecutionLogEvent(event)).toBe(true)
    expect(event.type).toBe('STDERR')

    expect(event.payload.text).toBe(
      'ValueError: Invalid value\n',
    )
  })

  it('does not classify diagnostics as log events', () => {
    const event: ExecutionEvent = {
      ...ENVELOPE,
      type: 'DIAGNOSTIC',

      payload: {
        diagnostic: {
          diagnosticId: 'diagnostic-001',
          severity: 'ERROR',
          code: 'PROCESS_FAILED',
          message: 'Python execution failed.',
          origin: 'USER_CODE',

          location: {
            path: 'src/pricing.py',
            line: 12,
            column: 3,
          },
        },
      },
    }

    expect(isExecutionLogEvent(event)).toBe(false)

    expect(
      event.payload.diagnostic.location?.line,
    ).toBe(12)
  })

  it('represents stopping with its authoritative reason', () => {
    const event: ExecutionEventOf<'STATE_CHANGED'> = {
      ...ENVELOPE,
      type: 'STATE_CHANGED',

      payload: {
        state: 'STOPPING',
        stateRevision: 3,
        stopReason: 'USER_CANCELLED',
      },
    }

    expect(event.payload.state).toBe('STOPPING')
    expect(event.payload.stopReason).toBe('USER_CANCELLED')
  })

  it('does not permit a terminal state change payload', () => {
    expectTypeOf<
      ExecutionStateChangedPayload['state']
    >().not.toMatchTypeOf<'SUCCEEDED'>()

    expectTypeOf<{
      state: 'SUCCEEDED'
      stateRevision: number
    }>().not.toMatchTypeOf<ExecutionStateChangedPayload>()
  })

  it('requires a stop reason for STOPPING', () => {
    expectTypeOf<{
      state: 'STOPPING'
      stateRevision: number
    }>().not.toMatchTypeOf<ExecutionStateChangedPayload>()
  })

  it('represents progress independently of lifecycle state', () => {
    const event: ExecutionEventOf<'PROGRESS'> = {
      ...ENVELOPE,
      type: 'PROGRESS',

      payload: {
        fraction: 0.75,
        message: 'Calculating scenarios',
      },
    }

    expect(event.payload.fraction).toBe(0.75)
  })

  it('preserves output truncation information', () => {
    const event: ExecutionEventOf<'OUTPUT_TRUNCATED'> = {
      ...ENVELOPE,
      type: 'OUTPUT_TRUNCATED',

      payload: {
        channel: 'STDOUT',
        reason: 'OUTPUT_LIMIT',
      },
    }

    expect(event.payload.channel).toBe('STDOUT')
    expect(event.payload.reason).toBe('OUTPUT_LIMIT')
  })

  it('distinguishes result availability from completion', () => {
    const available: ExecutionEventOf<'RESULT_AVAILABLE'> = {
      ...ENVELOPE,
      type: 'RESULT_AVAILABLE',

      payload: {
        resultId: RESULT_ID,
      },
    }

    const completed: ExecutionEventOf<'EXECUTION_COMPLETED'> = {
      ...ENVELOPE,
      eventSequence: 2,
      type: 'EXECUTION_COMPLETED',

      payload: {
        state: 'SUCCEEDED',
        stateRevision: 4,
        resultId: RESULT_ID,
        completedAt: COMPLETED,
      },
    }

    expect(available.payload).not.toHaveProperty('state')

    expect(completed.payload.state).toBe('SUCCEEDED')

    expect(completed.payload.resultId).toBe(
      available.payload.resultId,
    )
  })

  it('requires terminal completion evidence', () => {
    expectTypeOf<{
      state: 'RUNNING'
      stateRevision: number
      resultId: string
      completedAt: string
    }>().not.toMatchTypeOf<ExecutionCompletedPayload>()
  })
})

// ============================================================
// Event cursor contracts
// ============================================================

describe('Execution event pagination', () => {
  it('represents an ordered event page', () => {
    const page: ExecutionEventPage = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,

      events: [
        {
          ...ENVELOPE,
          type: 'STDOUT',
          payload: {
            text: 'first\n',
          },
        },
        {
          ...ENVELOPE,
          eventSequence: 2,
          type: 'STDOUT',
          payload: {
            text: 'second\n',
          },
        },
      ],

      earliestAvailableSequence: 1,
      latestSequence: 5,
      nextAfterSequence: 2,
      hasMore: true,
    }

    expect(
      page.events.map(event => event.eventSequence),
    ).toEqual([1, 2])

    expect(page.nextAfterSequence).toBe(2)
    expect(page.hasMore).toBe(true)
  })

  it('represents an empty page without resetting its cursor', () => {
    const page: ExecutionEventPage = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      events: [],
      earliestAvailableSequence: 1,
      latestSequence: 8,
      nextAfterSequence: 8,
      hasMore: false,
    }

    expect(page.events).toHaveLength(0)
    expect(page.nextAfterSequence).toBe(8)
  })

  it('accepts non-negative safe integer cursors', () => {
    for (const cursor of [
      0,
      1,
      100,
      Number.MAX_SAFE_INTEGER,
    ]) {
      expect(
        isValidExecutionEventCursor(cursor),
      ).toBe(true)
    }
  })

  it('rejects unsafe and malformed cursors', () => {
    for (const cursor of [
      -1,
      1.5,
      NaN,
      Infinity,
      Number.MAX_SAFE_INTEGER + 1,
      '10',
      null,
      undefined,
      {},
    ]) {
      expect(
        isValidExecutionEventCursor(cursor),
      ).toBe(false)
    }
  })
})

// ============================================================
// Native process evidence
// ============================================================

describe('Execution launch evidence', () => {
  it('recognizes a confirmed process launch', () => {
    const process: ExecutionProcessEvidence = {
      launched: true,
      startedAt: NOW,
      exitedAt: COMPLETED,
      exitCode: 0,
    }

    expect(
      classifyExecutionLaunch(process),
    ).toBe('LAUNCHED')
  })

  it('recognizes a confirmed non-launch', () => {
    expect(
      classifyExecutionLaunch({
        launched: false,
      }),
    ).toBe('NOT_LAUNCHED')
  })

  it('preserves unknown launch evidence', () => {
    const process: ExecutionUnknownLaunchProcess = {
      launched: null,
      launchStatus: 'UNKNOWN',
    }

    expect(
      classifyExecutionLaunch(process),
    ).toBe('UNKNOWN')

    expect(process.launched).toBeNull()

    expect(process).not.toHaveProperty('startedAt')
    expect(process).not.toHaveProperty('exitCode')
  })

  it('does not permit fabricated unknown-launch timestamps', () => {
    expectTypeOf<{
      launched: null
      launchStatus: 'UNKNOWN'
      startedAt: string
    }>().not.toMatchTypeOf<ExecutionProcessEvidence>()
  })

  it('does not permit exit evidence for confirmed non-launch', () => {
    expectTypeOf<{
      launched: false
      exitCode: number
    }>().not.toMatchTypeOf<ExecutionProcessEvidence>()
  })

  it('does not permit simultaneous exit code and signal', () => {
    expectTypeOf<{
      launched: true
      exitCode: number
      terminationSignal: string
    }>().not.toMatchTypeOf<ExecutionProcessEvidence>()
  })
})

// ============================================================
// Output evidence
// ============================================================

describe('Execution output collection evidence', () => {
  it('distinguishes complete empty output from unavailable output', () => {
    const output: ExecutionOutputEvidence = {
      status: 'COMPLETE',
      stdout: {
        capturedBytes: 0,
      },
      stderr: {
        capturedBytes: 0,
      },
    }

    expect(isExecutionOutputAvailable(output)).toBe(true)
    expect(isExecutionOutputComplete(output)).toBe(true)
  })

  it('preserves partial output as available but incomplete', () => {
    const output: ExecutionOutputEvidence = {
      status: 'PARTIAL',
      reason: 'OUTPUT_LIMIT',

      stdout: {
        capturedBytes: 1024,
        discardedBytes: 512,
      },

      stderr: {
        capturedBytes: 0,
      },
    }

    expect(isExecutionOutputAvailable(output)).toBe(true)
    expect(isExecutionOutputComplete(output)).toBe(false)
    expect(output.stdout.discardedBytes).toBe(512)
  })

  it('does not classify unavailable output as empty success', () => {
    const output: ExecutionOutputEvidence = {
      status: 'UNAVAILABLE',
      reason: 'COLLECTION_FAILED',

      stdout: {
        capturedBytes: 0,
      },

      stderr: {
        capturedBytes: 0,
      },
    }

    expect(isExecutionOutputAvailable(output)).toBe(false)
    expect(isExecutionOutputComplete(output)).toBe(false)
  })

  it('recognizes output that is not applicable', () => {
    const output: ExecutionOutputEvidence = {
      status: 'NOT_APPLICABLE',

      stdout: {
        capturedBytes: 0,
      },

      stderr: {
        capturedBytes: 0,
      },
    }

    expect(isExecutionOutputAvailable(output)).toBe(false)
    expect(isExecutionOutputComplete(output)).toBe(false)
  })

  it('requires an explanation for partial output', () => {
    expectTypeOf<{
      status: 'PARTIAL'
      stdout: {
        capturedBytes: number
      }
      stderr: {
        capturedBytes: number
      }
    }>().not.toMatchTypeOf<ExecutionOutputEvidence>()
  })
})

// ============================================================
// Terminal execution results
// ============================================================

describe('Terminal execution result contracts', () => {
  it('represents successful SCRIPT execution', () => {
    const result: ExecutionResult = {
      ...createResultBase(),

      state: 'SUCCEEDED',

      process: {
        launched: true,
        startedAt: NOW,
        exitedAt: COMPLETED,
        exitCode: 0,
      },
    }

    expect(result.state).toBe('SUCCEEDED')
    expect(result.process.exitCode).toBe(0)
    expect(result.output.stdout.capturedBytes).toBe(6)

    expect(
      result.reproducibility.source.revisionId,
    ).toBe('revision-012')
  })

  it('represents a failed process with confirmed launch', () => {
    const result: ExecutionResult = {
      ...createResultBase(),

      state: 'FAILED',

      process: {
        launched: true,
        startedAt: NOW,
        exitedAt: COMPLETED,
        exitCode: 1,
      },

      error: {
        code: 'PROCESS_FAILED',
        message: 'Python process failed.',
        retryable: false,
      },
    }

    expect(result.state).toBe('FAILED')
    expect(result.process.exitCode).toBe(1)
    expect(result.error.code).toBe('PROCESS_FAILED')
  })

  it('represents unknown-launch infrastructure recovery', () => {
    const result: ExecutionResult = {
      ...createResultBase(),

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

      resourceUsage: {},

      stopReason: 'INFRASTRUCTURE_FAILURE',

      error: {
        code: 'INFRASTRUCTURE_FAILURE',
        message: 'Recovered execution with unknown launch.',
        retryable: false,
      },
    }

    expect(
      classifyExecutionLaunch(result.process),
    ).toBe('UNKNOWN')

    expect(result.resourceUsage).toEqual({})
    expect(result.diagnostics).toEqual([])

    expect(
      isExecutionOutputAvailable(result.output),
    ).toBe(false)
  })

  it('represents cancellation before native launch', () => {
    const result: ExecutionResult = {
      ...createResultBase(),

      state: 'CANCELLED',

      process: {
        launched: false,
      },

      output: {
        status: 'NOT_APPLICABLE',

        stdout: {
          capturedBytes: 0,
        },

        stderr: {
          capturedBytes: 0,
        },
      },

      resourceUsage: {},

      stopReason: 'USER_CANCELLED',
    }

    expect(result.state).toBe('CANCELLED')

    expect(
      classifyExecutionLaunch(result.process),
    ).toBe('NOT_LAUNCHED')
  })

  it('represents deadline expiration', () => {
    const result: ExecutionResult = {
      ...createResultBase(),

      state: 'TIMED_OUT',

      process: {
        launched: true,
        startedAt: NOW,
        exitedAt: COMPLETED,
        terminationSignal: 'SIGKILL',
      },

      stopReason: 'DEADLINE_EXCEEDED',
    }

    expect(result.state).toBe('TIMED_OUT')

    expect(result.stopReason).toBe(
      'DEADLINE_EXCEEDED',
    )
  })

  it('does not permit successful results with unknown launch', () => {
    expectTypeOf<
      ExecutionResultBase & {
        state: 'SUCCEEDED'
        process: ExecutionUnknownLaunchProcess
      }
    >().not.toMatchTypeOf<ExecutionResult>()
  })

  it('does not permit failed results without an error', () => {
    expectTypeOf<
      ExecutionResultBase & {
        state: 'FAILED'
        process: {
          launched: false
        }
      }
    >().not.toMatchTypeOf<ExecutionResult>()
  })
})

// ============================================================
// Quantitative result metadata
// ============================================================

describe('Structured quantitative result evidence', () => {
  it('preserves high-precision decimal metric values', () => {
    const metric: ExecutionMetric = {
      metricId: 'pnl',
      name: 'Profit and Loss',
      value: '1234567890.123456789',
      unit: 'USD',
      currency: 'USD',
      origin: 'USER_CODE',
    }

    expect(typeof metric.value).toBe('string')

    expect(metric.value).toBe(
      '1234567890.123456789',
    )
  })

  it('supports numeric quantitative metrics', () => {
    const metric: ExecutionMetric = {
      metricId: 'sharpe',
      name: 'Sharpe Ratio',
      value: 1.75,
      unit: 'ratio',
      origin: 'USER_CODE',
    }

    expect(metric.value).toBe(1.75)
  })

  it('keeps artifact expiration separate from original results', () => {
    const availability: ExecutionArtifactAvailability = {
      contractVersion: '1.0',
      executionId: EXECUTION_ID,
      artifactId: 'artifact-001',
      status: 'EXPIRED',
      reason: 'CONTENT_EXPIRED',
    }

    expect(availability.status).toBe('EXPIRED')

    expect(availability.reason).toBe(
      'CONTENT_EXPIRED',
    )
  })

  it('does not expose private storage references', () => {
    const reproducibility = createReproducibility()

    expect(
      reproducibility.source,
    ).not.toHaveProperty('archiveRef')

    expect(
      reproducibility.source,
    ).not.toHaveProperty('archiveSizeBytes')

    expect(
      reproducibility.environment,
    ).not.toHaveProperty('workerId')
  })
})

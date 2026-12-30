import {
  describe,
  expect,
  it,
} from 'vitest'

import type {
  ExecutionDiagnosticPayload,
  ExecutionEvent,
} from '../api/researchExecutionEvidence'

import {
  EXECUTION_CONSOLE_PAGE_SIZE,
  filterExecutionConsole,
  formatExecutionDiagnosticLocation,
  pageExecutionConsole,
  projectExecutionConsole,
} from '../types/executionConsole'

const EVENT_BASE = {
  contractVersion: '1.0' as const,
  executionId: 'execution-001',
  occurredAt: '2026-11-30T17:00:04Z',
}

const WARNING: ExecutionDiagnosticPayload['diagnostic'] = {
  diagnosticId: 'diag-1',
  severity: 'WARNING',
  code: 'PROCESS_FAILED',
  message: 'Example warning',
  origin: 'USER_CODE',
  location: {
    path: 'src/pricing.py',
    line: 1,
  },
}

const EVENTS: readonly ExecutionEvent[] = [
  {
    ...EVENT_BASE,
    eventSequence: 1,
    type: 'STATE_CHANGED',
    payload: {
      state: 'QUEUED',
      stateRevision: 1,
    },
  },
  {
    ...EVENT_BASE,
    eventSequence: 2,
    type: 'STDOUT',
    payload: {
      text: 'hello\n',
    },
  },
  {
    ...EVENT_BASE,
    eventSequence: 3,
    type: 'STDERR',
    payload: {
      text: 'warning\n',
    },
  },
  {
    ...EVENT_BASE,
    eventSequence: 4,
    type: 'PROGRESS',
    payload: {
      fraction: 0.5,
    },
  },
  {
    ...EVENT_BASE,
    eventSequence: 5,
    type: 'DIAGNOSTIC',
    payload: {
      diagnostic: WARNING,
    },
  },
  {
    ...EVENT_BASE,
    eventSequence: 6,
    type: 'OUTPUT_TRUNCATED',
    payload: {
      channel: 'COMBINED',
      reason: 'OUTPUT_LIMIT',
    },
  },
  {
    ...EVENT_BASE,
    eventSequence: 7,
    type: 'RESULT_AVAILABLE',
    payload: {
      resultId: 'result-001',
    },
  },
  {
    ...EVENT_BASE,
    eventSequence: 8,
    type: 'EXECUTION_COMPLETED',
    payload: {
      state: 'SUCCEEDED',
      stateRevision: 5,
      resultId: 'result-001',
      completedAt: EVENT_BASE.occurredAt,
    },
  },
]

describe('Execution console evidence projection', () => {
  it('starts empty without fabricated execution evidence', () => {
    const model = projectExecutionConsole([])

    expect(model.entries).toEqual([])
    expect(model.problems).toEqual([])

    expect(model.counts).toEqual({
      stdout: 0,
      stderr: 0,
      errors: 0,
      warnings: 0,
      info: 0,
      truncations: 0,
    })
  })

  it('preserves every accepted event in sequence order', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(
      model.entries.map((entry) => entry.sequence),
    ).toEqual([1, 2, 3, 4, 5, 6, 7, 8])

    expect(
      model.entries.every(
        (entry) => entry.occurredAt === EVENT_BASE.occurredAt,
      ),
    ).toBe(true)
  })

  it('preserves stdout text without trimming or rewriting it', () => {
    const rawText = '  hello\n\nworld\t\n'

    const events: readonly ExecutionEvent[] = [
      {
        ...EVENT_BASE,
        eventSequence: 1,
        type: 'STDOUT',
        payload: {
          text: rawText,
        },
      },
    ]

    const model = projectExecutionConsole(events)

    expect(model.entries[0]).toMatchObject({
      kind: 'stdout',
      label: 'STDOUT',
      text: rawText,
    })

    expect(model.counts.stdout).toBe(1)
  })

  it('does not convert stderr into structured error diagnostics', () => {
    const events: readonly ExecutionEvent[] = [
      {
        ...EVENT_BASE,
        eventSequence: 1,
        type: 'STDERR',
        payload: {
          text: 'Traceback example\n',
        },
      },
    ]

    const model = projectExecutionConsole(events)

    expect(model.entries[0].kind).toBe('stderr')
    expect(model.counts.stderr).toBe(1)
    expect(model.counts.errors).toBe(0)
    expect(model.problems).toEqual([])
  })

  it('preserves structured diagnostic evidence and identity', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(model.problems).toEqual([
      {
        sequence: 5,
        occurredAt: EVENT_BASE.occurredAt,
        diagnostic: WARNING,
      },
    ])

    expect(model.counts.warnings).toBe(1)
  })

  it('counts error warning and informational diagnostics separately', () => {
    const events: readonly ExecutionEvent[] = [
      {
        ...EVENT_BASE,
        eventSequence: 1,
        type: 'DIAGNOSTIC',
        payload: {
          diagnostic: {
            ...WARNING,
            diagnosticId: 'warning-1',
            severity: 'WARNING',
          },
        },
      },
      {
        ...EVENT_BASE,
        eventSequence: 2,
        type: 'DIAGNOSTIC',
        payload: {
          diagnostic: {
            ...WARNING,
            diagnosticId: 'error-1',
            severity: 'ERROR',
          },
        },
      },
      {
        ...EVENT_BASE,
        eventSequence: 3,
        type: 'DIAGNOSTIC',
        payload: {
          diagnostic: {
            ...WARNING,
            diagnosticId: 'info-1',
            severity: 'INFO',
          },
        },
      },
    ]

    const model = projectExecutionConsole(events)

    expect(model.counts.errors).toBe(1)
    expect(model.counts.warnings).toBe(1)
    expect(model.counts.info).toBe(1)
    expect(model.problems).toHaveLength(3)
  })

  it('formats diagnostic paths with optional line and column information', () => {
    expect(
      formatExecutionDiagnosticLocation(WARNING),
    ).toBe('src/pricing.py:1')

    expect(
      formatExecutionDiagnosticLocation({
        ...WARNING,
        location: {
          path: 'src/pricing.py',
          line: 7,
          column: 12,
        },
      }),
    ).toBe('src/pricing.py:7:12')

    const diagnosticWithoutLocation:
      ExecutionDiagnosticPayload['diagnostic'] = {
        diagnosticId: 'diag-no-location',
        severity: 'INFO',
        code: 'PROCESS_FAILED',
        message: 'No source location',
        origin: 'APPLICATION',
      }

    expect(
      formatExecutionDiagnosticLocation(
        diagnosticWithoutLocation,
      ),
    ).toBeNull()
  })

  it('reports progress from server evidence', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(model.entries[3]).toMatchObject({
      label: 'Progress',
      text: '50%',
    })
  })

  it('retains a supplied progress message', () => {
    const model = projectExecutionConsole([
      {
        ...EVENT_BASE,
        eventSequence: 1,
        type: 'PROGRESS',
        payload: {
          fraction: 0.25,
          message: 'Loading data',
        },
      },
    ])

    expect(model.entries[0].text).toBe(
      '25% · Loading data',
    )
  })

  it('preserves the authoritative stopping reason', () => {
    const model = projectExecutionConsole([
      {
        ...EVENT_BASE,
        eventSequence: 1,
        type: 'STATE_CHANGED',
        payload: {
          state: 'STOPPING',
          stateRevision: 4,
          stopReason: 'USER_CANCELLED',
        },
      },
    ])

    expect(model.entries[0].text).toBe(
      'STOPPING (revision 4) · USER_CANCELLED',
    )
  })

  it('retains server output truncation evidence', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(model.counts.truncations).toBe(1)

    expect(model.entries[5]).toMatchObject({
      kind: 'system',
      label: 'Truncated',
      text: 'COMBINED · OUTPUT_LIMIT',
    })
  })

  it('displays result identity and terminal event evidence separately', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(model.entries[6]).toMatchObject({
      label: 'Result',
      text: 'Available: result-001',
    })

    expect(model.entries[7]).toMatchObject({
      label: 'Completion event',
      text: 'SUCCEEDED (revision 5) · Result: result-001',
    })
  })

  it('projects a new execution independently of previous evidence', () => {
    const previous = projectExecutionConsole(EVENTS)
    const next = projectExecutionConsole([])

    expect(previous.entries).toHaveLength(8)
    expect(next.entries).toHaveLength(0)
    expect(next.problems).toHaveLength(0)
    expect(next.counts.truncations).toBe(0)
  })
})

describe('Execution console presentation filters', () => {
  it('preserves the original collection for the all-events filter', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(
      filterExecutionConsole(model.entries, 'all'),
    ).toBe(model.entries)
  })

  it('filters stdout and stderr without modifying source evidence', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(
      filterExecutionConsole(model.entries, 'stdout')
        .map((entry) => entry.text),
    ).toEqual(['hello\n'])

    expect(
      filterExecutionConsole(model.entries, 'stderr')
        .map((entry) => entry.text),
    ).toEqual(['warning\n'])

    expect(model.entries).toHaveLength(8)
  })

  it('keeps diagnostics and truncation in the system filter', () => {
    const model = projectExecutionConsole(EVENTS)

    expect(
      filterExecutionConsole(model.entries, 'system')
        .map((entry) => entry.sequence),
    ).toEqual([1, 4, 5, 6, 7, 8])
  })
})

describe('Execution console bounded presentation', () => {
  it('handles an empty evidence collection', () => {
    expect(
      pageExecutionConsole([], null),
    ).toEqual({
      page: 0,
      pageCount: 1,
      start: 0,
      end: 0,
      total: 0,
      items: [],
    })
  })

  it('follows the newest page by default', () => {
    const entries = Array.from(
      { length: 205 },
      (_, index) => index,
    )

    const page = pageExecutionConsole(entries, null)

    expect(page.page).toBe(2)
    expect(page.pageCount).toBe(3)
    expect(page.total).toBe(205)

    expect(page.items).toEqual([
      200, 201, 202, 203, 204,
    ])
  })

  it('limits rendered entries and clamps unavailable pages', () => {
    const entries = Array.from(
      { length: 205 },
      (_, index) => index,
    )

    expect(
      pageExecutionConsole(entries, 0).items,
    ).toHaveLength(EXECUTION_CONSOLE_PAGE_SIZE)

    expect(
      pageExecutionConsole(entries, -1).page,
    ).toBe(0)

    expect(
      pageExecutionConsole(entries, 99).page,
    ).toBe(2)
  })

  it('preserves an explicitly selected older page during new evidence arrival', () => {
    const initial = Array.from(
      { length: 150 },
      (_, index) => index,
    )

    const extended = Array.from(
      { length: 350 },
      (_, index) => index,
    )

    expect(
      pageExecutionConsole(extended, 0).items,
    ).toEqual(
      pageExecutionConsole(initial, 0).items,
    )

    expect(
      pageExecutionConsole(extended, null).page,
    ).toBe(3)
  })
})
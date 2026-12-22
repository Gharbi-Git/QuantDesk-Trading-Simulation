import type {
  ExecutionDiagnosticPayload,
  ExecutionEvent,
} from '../api/researchExecutionEvidence'

export type ExecutionConsoleFilter =
  | 'all'
  | 'stdout'
  | 'stderr'
  | 'system'

export type ExecutionConsoleEntry = {
  sequence: number
  occurredAt: string
  kind: 'stdout' | 'stderr' | 'system'
  label: string
  text: string
}

export type ExecutionConsoleProblem = {
  sequence: number
  occurredAt: string
  diagnostic: ExecutionDiagnosticPayload['diagnostic']
}

export type ExecutionConsoleModel = {
  entries: readonly ExecutionConsoleEntry[]
  problems: readonly ExecutionConsoleProblem[]
  counts: {
    stdout: number
    stderr: number
    errors: number
    warnings: number
    info: number
    truncations: number
  }
}

const percent = new Intl.NumberFormat('en', {
  style: 'percent',
  maximumFractionDigits: 2,
})

export function formatExecutionDiagnosticLocation(
  diagnostic: ExecutionConsoleProblem['diagnostic'],
): string | null {
  const location = diagnostic.location

  if (!location) return null

  return location.path + ':' + location.line +
    (location.column === undefined ? '' : ':' + location.column)
}

export function projectExecutionConsole(
  events: readonly ExecutionEvent[],
): ExecutionConsoleModel {
  const entries: ExecutionConsoleEntry[] = []
  const problems: ExecutionConsoleProblem[] = []

  const counts = {
    stdout: 0,
    stderr: 0,
    errors: 0,
    warnings: 0,
    info: 0,
    truncations: 0,
  }

  for (const event of events) {
    const append = (
      kind: ExecutionConsoleEntry['kind'],
      label: string,
      text: string,
    ) => {
      entries.push({
        sequence: event.eventSequence,
        occurredAt: event.occurredAt,
        kind,
        label,
        text,
      })
    }

    switch (event.type) {
      case 'STDOUT':
        counts.stdout++
        append('stdout', 'STDOUT', event.payload.text)
        break

      case 'STDERR':
        counts.stderr++
        append('stderr', 'STDERR', event.payload.text)
        break

      case 'STATE_CHANGED': {
        const {
          state,
          stateRevision,
          stopReason,
        } = event.payload

        append(
          'system',
          'State',
          state + ' (revision ' + stateRevision + ')' +
            (stopReason ? ' · ' + stopReason : ''),
        )

        break
      }

      case 'PROGRESS': {
        const {
          fraction,
          message,
        } = event.payload

        append(
          'system',
          'Progress',
          percent.format(fraction) +
            (message ? ' · ' + message : ''),
        )

        break
      }

      case 'DIAGNOSTIC': {
        const { diagnostic } = event.payload

        problems.push({
          sequence: event.eventSequence,
          occurredAt: event.occurredAt,
          diagnostic,
        })

        switch (diagnostic.severity) {
          case 'ERROR':
            counts.errors++
            break

          case 'WARNING':
            counts.warnings++
            break

          case 'INFO':
            counts.info++
            break
        }

        const location =
          formatExecutionDiagnosticLocation(diagnostic)

        append(
          'system',
          diagnostic.severity,
          diagnostic.code + ' · ' + diagnostic.message +
            (location ? '\n' + location : ''),
        )

        break
      }

      case 'OUTPUT_TRUNCATED':
        counts.truncations++

        append(
          'system',
          'Truncated',
          event.payload.channel + ' · ' + event.payload.reason,
        )

        break

      case 'RESULT_AVAILABLE':
        append(
          'system',
          'Result',
          'Available: ' + event.payload.resultId,
        )

        break

      case 'EXECUTION_COMPLETED':
        append(
          'system',
          'Completion event',
          event.payload.state +
            ' (revision ' + event.payload.stateRevision +
            ') · Result: ' + event.payload.resultId,
        )

        break

      default: {
        const unhandled: never = event

        throw new Error(
          'Unsupported execution event: ' + String(unhandled),
        )
      }
    }
  }

  return {
    entries,
    problems,
    counts,
  }
}

export function filterExecutionConsole(
  entries: readonly ExecutionConsoleEntry[],
  filter: ExecutionConsoleFilter,
): readonly ExecutionConsoleEntry[] {
  return filter === 'all'
    ? entries
    : entries.filter((entry) => entry.kind === filter)
}

export const EXECUTION_CONSOLE_PAGE_SIZE = 100

export function pageExecutionConsole<T>(
  entries: readonly T[],
  requestedPage: number | null,
) {
  const pageCount = Math.max(
    1,
    Math.ceil(
      entries.length / EXECUTION_CONSOLE_PAGE_SIZE,
    ),
  )

  const page = requestedPage === null
    ? pageCount - 1
    : Math.min(
        Math.max(0, requestedPage),
        pageCount - 1,
      )

  const start =
    page * EXECUTION_CONSOLE_PAGE_SIZE

  return {
    page,
    pageCount,
    start,
    end: Math.min(
      start + EXECUTION_CONSOLE_PAGE_SIZE,
      entries.length,
    ),
    total: entries.length,
    items: entries.slice(
      start,
      start + EXECUTION_CONSOLE_PAGE_SIZE,
    ),
  }
}
import { describe, expect, it } from 'vitest'
import { decodeResearchPlot, parseResearchPlots, readResearchPlots } from '../types/researchPlots'
import { PLOT_PREFIX } from '../types/researchConsolePresentation'
import type { ExecutionEventPage, ExecutionResult } from '../api/researchExecutionEvidence'

const plot = { kind: 'line', title: 'Equity', xLabel: 'Day', yLabel: 'Value', x: ['1', '2'], series: [{ name: 'NAV', values: [100, 103] }] }
const frame = PLOT_PREFIX + JSON.stringify(plot) + '\n'
const id = '11111111-1111-4111-8111-111111111111'
const resultId = '22222222-2222-4222-8222-222222222222'
const completedAt = '2026-12-23T00:00:00Z'
const envelope = { contractVersion: '1.0' as const, executionId: id, occurredAt: completedAt }
function result(): ExecutionResult {
  return { executionId: id, resultId, state: 'SUCCEEDED', completedAt,
    output: { status: 'COMPLETE', stdout: { capturedBytes: new TextEncoder().encode(frame).length, discardedBytes: 0 } } } as ExecutionResult
}
function page(): ExecutionEventPage {
  return {
    contractVersion: '1.0', executionId: id, earliestAvailableSequence: 1,
    latestSequence: 3, nextAfterSequence: 3, hasMore: false,
    events: [
      { ...envelope, eventSequence: 1, type: 'STDOUT', payload: { text: frame.slice(0, 30) } },
      { ...envelope, eventSequence: 2, type: 'STDOUT', payload: { text: frame.slice(30) } },
      { ...envelope, eventSequence: 3, type: 'EXECUTION_COMPLETED', payload: { state: 'SUCCEEDED', stateRevision: 5, resultId, completedAt } },
    ],
  } as ExecutionEventPage
}
describe('FE14 plot previews', () => {
  it('preserves finite values and rejects invalid dimensions and PNGs', () => {
    expect(decodeResearchPlot(plot)).toEqual(plot)
    expect(() => decodeResearchPlot({ ...plot, series: [{ name: 'NAV', values: [Infinity, 1] }] })).toThrow()
    expect(() => decodeResearchPlot({ ...plot, x: ['1', '2', '3'] })).toThrow()
    expect(() => decodeResearchPlot({ kind: 'png', title: 'Bad', base64: 'YWJj' })).toThrow()
    expect(parseResearchPlots(frame + PLOT_PREFIX + 'bad\n')).toEqual({ plots: [plot], rejected: 1 })
  })
  it('reassembles stdout frames and requires matching terminal evidence', async () => {
    const signal = new AbortController().signal
    await expect(readResearchPlots(result(), async () => page(), signal)).resolves.toEqual({ plots: [plot], rejected: 0 })
    const broken = page()
    broken.events.pop()
    await expect(readResearchPlots(result(), async () => broken, signal)).rejects.toThrow()
  })
  it('rejects mismatched output byte counts', async () => {
    const wrong = result()
    wrong.output.stdout.capturedBytes++
    await expect(readResearchPlots(wrong, async () => page(), new AbortController().signal)).rejects.toThrow()
  })
})

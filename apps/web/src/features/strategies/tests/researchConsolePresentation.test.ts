import { describe, expect, it } from 'vitest'
import { consoleBlocks, exportConsole, readableConsoleText, PLOT_PREFIX } from '../types/researchConsolePresentation'
import type { ExecutionConsoleEntry } from '../types/executionConsole'

const entry = (sequence: number, kind: ExecutionConsoleEntry['kind'], text: string): ExecutionConsoleEntry =>
  ({ sequence, kind, text, label: kind, occurredAt: '2026-12-23T00:00:00Z' })

describe('FE12 console presentation', () => {
  it('preserves chunk boundaries without injecting spaces or newlines', () => {
    const blocks = consoleBlocks([entry(1, 'stdout', '  A\n'), entry(2, 'stdout', '\tB')], 'stdout')
    expect(blocks).toHaveLength(1)
    expect(exportConsole(blocks, 'stdout')).toBe('  A\n\tB')
  })
  it('preserves ordered raw events and process filtering separately', () => {
    const events = [entry(1, 'system', 'RUNNING'), entry(2, 'stdout', 'hello'), entry(3, 'stderr', 'error')]
    expect(consoleBlocks(events, 'all')).toHaveLength(3)
    expect(consoleBlocks(events, 'process').map(e => e.kind)).toEqual(['stdout', 'stderr'])
    expect(consoleBlocks(events, 'process', 'ERROR')).toHaveLength(1)
  })
  it('hides frames only in readable views and retains raw export', () => {
    const frame = PLOT_PREFIX + '{}\n'
    const block = consoleBlocks([entry(1, 'stdout', frame)], 'stdout')[0]
    expect(readableConsoleText(block, 'stdout')).toContain('Research preview frame')
    expect(readableConsoleText(block, 'all')).toBe(frame)
    expect(exportConsole([block], 'stdout')).toBe(frame)
  })
})

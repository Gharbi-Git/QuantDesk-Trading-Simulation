import type { ExecutionConsoleEntry } from './executionConsole'

export type ConsoleView = 'process' | 'stdout' | 'stderr' | 'system' | 'all'
export type ConsoleBlock = ExecutionConsoleEntry & { lastSequence: number }
export const PLOT_PREFIX = '@@QUANTDESK_PLOT_V1@@ '
export const FILE_PREFIX = '@@QUANTDESK_FILE_V1@@ '

export function consoleBlocks(
  entries: readonly ExecutionConsoleEntry[],
  view: ConsoleView,
  search = '',
): ConsoleBlock[] {
  const blocks: ConsoleBlock[] = []
  for (const entry of entries) {
    if (view === 'process' && entry.kind === 'system') continue
    if (view !== 'all' && view !== 'process' && entry.kind !== view) continue
    const previous = blocks.at(-1)
    if (view !== 'all' && entry.kind !== 'system' && previous?.kind === entry.kind) {
      previous.text += entry.text
      previous.lastSequence = entry.sequence
    } else {
      blocks.push({ ...entry, lastSequence: entry.sequence })
    }
  }
  const query = search.toLowerCase()
  return blocks.filter(block => !query || block.text.toLowerCase().includes(query)
    || block.label.toLowerCase().includes(query))
}

export function readableConsoleText(block: ConsoleBlock, view: ConsoleView): string {
  if (view === 'all' || block.kind !== 'stdout') return block.text
  return block.text.split('\n').map(line => line.startsWith(PLOT_PREFIX)
    ? '[Research preview frame — inspect Results; raw export retains the original]'
    : line.startsWith(FILE_PREFIX)
      ? '[Generated file export — inspect Results or Run outputs]'
      : line).join('\n')
}

export function exportConsole(blocks: readonly ConsoleBlock[], view: ConsoleView): string {
  if (view === 'stdout' || view === 'stderr') return blocks.map(block => block.text).join('')
  return blocks.map(block => {
    const sequence = block.lastSequence === block.sequence
      ? String(block.sequence) : block.sequence + '–' + block.lastSequence
    return '[' + block.label + ' #' + sequence + ']\n' + block.text
  }).join('\n')
}

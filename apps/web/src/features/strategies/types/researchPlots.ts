import { decodeResearchCsv } from './researchCsvPreview'
import { PLOT_PREFIX } from './researchConsolePresentation'
import type { ExecutionEventPage, ExecutionResult } from '../api/researchExecutionEvidence'

export type ResearchLinePlot = { kind: 'line'; title: string; xLabel: string; yLabel: string; x: string[]; series: { name: string; values: number[] }[] }
export type ResearchPngPlot = { kind: 'png'; title: string; bytes: Uint8Array<ArrayBuffer> }
export type ResearchCsvPlot = { kind: 'csv'; title: string; bytes: Uint8Array<ArrayBuffer>; rows: string[][] }
export type ResearchPlot = ResearchLinePlot | ResearchPngPlot | ResearchCsvPlot
const MAX_PNG = 384 * 1024
const MAX_EVENTS = 8192
const MAX_CAPTURE = 2 * 1024 * 1024

function record(value: unknown): Record<string, unknown> {
  if (typeof value !== 'object' || value === null || Array.isArray(value)) throw new Error('Expected plot object')
  return value as Record<string, unknown>
}
function label(value: unknown): string {
  if (typeof value !== 'string' || value.length > 100 || /[\u0000-\u001f\u007f]/.test(value))
    throw new Error('Invalid plot label')
  return value
}
function crc32(bytes: Uint8Array, start: number, end: number): number {
  let crc = 0xffffffff
  for (let i = start; i < end; i++) {
    crc ^= bytes[i]
    for (let bit = 0; bit < 8; bit++) crc = (crc >>> 1) ^ ((crc & 1) ? 0xedb88320 : 0)
  }
  return (crc ^ 0xffffffff) >>> 0
}
export function decodeResearchPng(value: unknown): Uint8Array<ArrayBuffer> {
  if (typeof value !== 'string' || value.length > Math.ceil(MAX_PNG / 3) * 4
    || !/^[A-Za-z0-9+/]+={0,2}$/.test(value)) throw new Error('PNG exceeds preview limit or is invalid')
  const decoded = atob(value)
  if (btoa(decoded) !== value || decoded.length > MAX_PNG) throw new Error('Invalid PNG encoding')
  const bytes = Uint8Array.from(decoded, char => char.charCodeAt(0))
  const signature = [137, 80, 78, 71, 13, 10, 26, 10]
  if (bytes.length < 45 || signature.some((byte, i) => byte !== bytes[i])) throw new Error('Invalid PNG signature')
  const view = new DataView(bytes.buffer)
  const allowed = new Set(['IHDR','PLTE','IDAT','IEND','tRNS','pHYs','cHRM','gAMA','sRGB','sBIT','bKGD','tIME','tEXt'])
  let offset = 8
  let imageData = false
  let imageEnd = false
  while (offset + 12 <= bytes.length) {
    const length = view.getUint32(offset)
    const end = offset + 12 + length
    if (end > bytes.length) throw new Error('Invalid PNG chunk length')
    const kind = String.fromCharCode(...bytes.subarray(offset + 4, offset + 8))
    if (!allowed.has(kind) || crc32(bytes, offset + 4, end - 4) !== view.getUint32(end - 4)) throw new Error('Unsupported or corrupt PNG chunk')
    if (offset === 8) {
      if (kind !== 'IHDR' || length !== 13) throw new Error('Invalid PNG header')
      const width = view.getUint32(offset + 8), height = view.getUint32(offset + 12)
      if (!width || !height || width > 1600 || height > 1200 || width * height > 2_000_000)
        throw new Error('PNG dimensions exceed preview limit')
    } else if (kind === 'IHDR') throw new Error('Duplicate PNG header')
    if (kind === 'IDAT') imageData = true
    if (kind === 'IEND') {
      if (length !== 0 || end !== bytes.length) throw new Error('Invalid PNG end')
      imageEnd = true
      break
    }
    offset = end
  }
  if (!imageData || !imageEnd) throw new Error('Incomplete PNG')
  return bytes
}

export function decodeResearchPlot(value: unknown): ResearchPlot {
  const p = record(value)
  const title = label(p.title)
  if (p.kind === 'csv') return { kind: 'csv', title, ...decodeResearchCsv(p.base64) }
  if (p.kind === 'png') return { kind: 'png', title, bytes: decodeResearchPng(p.base64) }
  if (p.kind !== 'line' || !Array.isArray(p.x) || p.x.length < 2 || p.x.length > 1000
    || !Array.isArray(p.series) || p.series.length < 1 || p.series.length > 4)
    throw new Error('Invalid plot shape')
  const x = p.x.map(label)
  const names = new Set<string>()
  const series = p.series.map(value => {
    const item = record(value)
    const name = label(item.name)
    if (names.has(name) || !Array.isArray(item.values) || item.values.length !== x.length
      || !item.values.every(v => typeof v === 'number' && Number.isFinite(v) && Math.abs(v) <= 1e100))
      throw new Error('Invalid series')
    names.add(name)
    return { name, values: item.values as number[] }
  })
  return { kind: 'line', title, xLabel: label(p.xLabel), yLabel: label(p.yLabel), x, series }
}
export function parseResearchPlots(stdout: string): { plots: ResearchPlot[]; rejected: number } {
  const plots: ResearchPlot[] = []
  let rejected = 0
  for (const line of stdout.split(/\r?\n/)) {
    if (!line.startsWith(PLOT_PREFIX)) continue
    if (plots.length >= 8 || line.length > 550000) { rejected++; continue }
    try { plots.push(decodeResearchPlot(JSON.parse(line.slice(PLOT_PREFIX.length)))) }
    catch { rejected++ }
  }
  return { plots, rejected }
}

type GetPage = (after: number, signal: AbortSignal) => Promise<ExecutionEventPage>
export function canReadResearchPlots(result: ExecutionResult): boolean {
  return result.output.status === 'COMPLETE' && result.output.stdout.capturedBytes <= MAX_CAPTURE
    && (result.output.stdout.discardedBytes ?? 0) === 0
}
export async function readResearchStdout(result: ExecutionResult, getPage: GetPage, signal: AbortSignal) {
  if (!canReadResearchPlots(result)) throw new Error('Complete bounded stdout is required.')
  const chunks: string[] = []
  let after = 0
  let latest: number | undefined
  let completed = false
  let bytes = 0
  for (let i = 0; i < MAX_EVENTS; i++) {
    signal.throwIfAborted()
    const page = await getPage(after, signal)
    if (page.executionId !== result.executionId || page.earliestAvailableSequence !== 1
      || page.latestSequence > MAX_EVENTS || (latest !== undefined && latest !== page.latestSequence)
      || !page.events.length) throw new Error('Complete ordered evidence is unavailable.')
    latest = page.latestSequence
    for (const event of page.events) {
      if (event.executionId !== result.executionId || event.eventSequence !== ++after || completed)
        throw new Error('Unexpected execution event order.')
      if (event.type === 'STDOUT') {
        chunks.push(event.payload.text)
        bytes += new TextEncoder().encode(event.payload.text).length
        if (bytes > MAX_CAPTURE) throw new Error('Preview byte ceiling exceeded.')
      } else if (event.type === 'OUTPUT_TRUNCATED' && (event.payload.channel === 'STDOUT' || event.payload.channel === 'COMBINED')) {
        throw new Error('Stdout is incomplete.')
      } else if (event.type === 'EXECUTION_COMPLETED') {
        if (event.payload.resultId !== result.resultId || event.payload.state !== result.state
          || Date.parse(event.payload.completedAt) !== Date.parse(result.completedAt))
          throw new Error('Terminal identity differs from the result.')
        completed = true
      }
    }
    if (page.nextAfterSequence !== after) throw new Error('Event cursor mismatch.')
    if (!page.hasMore) {
      if (!completed || after !== latest || bytes !== result.output.stdout.capturedBytes)
        throw new Error('Terminal evidence or stdout byte count does not match.')
      return chunks.join('')
    }
    if (completed) throw new Error('Unexpected events after completion.')
  }
  throw new Error('Event limit exceeded.')
}

export async function readResearchPlots(result: ExecutionResult, getPage: GetPage, signal: AbortSignal) {
  return parseResearchPlots(await readResearchStdout(result, getPage, signal))
}

import type { ExecutionResult, ExecutionEventPage } from '../api/researchExecutionEvidence'
import { FILE_PREFIX } from './researchConsolePresentation'
import { decodeResearchPng, readResearchStdout } from './researchPlots'
import { decodeResearchCsv, safeSpreadsheetCsv } from './researchCsvPreview'
import { downloadResearchBlob } from './researchDownload'

export const MAX_GENERATED_FILE_BYTES = 128 * 1024
export const MAX_GENERATED_TOTAL_BYTES = 256 * 1024
export const MAX_GENERATED_FILES = 8
export type GeneratedFile = {
  path: string
  kind: 'csv' | 'parquet' | 'png'
  bytes: Uint8Array<ArrayBuffer>
}

const reserved = /^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)/i
export function validGeneratedPath(path: unknown): path is string {
  return typeof path === 'string' && path.split('/').length <= 3
    && path.split('/').every(segment => /^[A-Za-z0-9_][A-Za-z0-9_.-]{0,99}$/.test(segment)
      && !segment.endsWith('.') && !reserved.test(segment))
}
export function bytesToBase64(bytes: Uint8Array): string {
  let raw = ''
  for (let n = 0; n < bytes.length; n += 8192) {
    raw += String.fromCharCode(...bytes.subarray(n, n + 8192))
  }
  return btoa(raw)
}
export function decodeFileBase64(value: unknown, max = MAX_GENERATED_FILE_BYTES): Uint8Array<ArrayBuffer> {
  if (typeof value !== 'string' || !value.length || value.length > Math.ceil(max / 3) * 4
    || !/^[A-Za-z0-9+/]+={0,2}$/.test(value)) throw new Error('Invalid base64 or file size')
  const raw = atob(value)
  if (raw.length > max || btoa(raw) !== value) throw new Error('Noncanonical base64 or file size')
  return Uint8Array.from(raw, c => c.charCodeAt(0))
}

export function isParquetContainer(bytes: Uint8Array): boolean {
  if (bytes.length < 12) return false
  const signature = (offset: number) => bytes[offset] === 80 && bytes[offset+1] === 65
    && bytes[offset+2] === 82 && bytes[offset+3] === 49
  const n = bytes.length
  const footer = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength).getUint32(n - 8, true)
  return signature(0) && signature(n - 4) && footer > 0 && footer <= n - 12
}
export function decodeUtf8File(bytes: Uint8Array): string {
  const content = new TextDecoder('utf-8', { fatal: true, ignoreBOM: true }).decode(bytes)
  if (/[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/.test(content)) throw new Error('Invalid text control character')
  return content
}

export function parseGeneratedFiles(stdout: string): { files: GeneratedFile[]; rejected: number } {
  const files: GeneratedFile[] = []
  const paths = new Set<string>()
  let total = 0, rejected = 0
  for (const line of stdout.split(/\r?\n/)) {
    if (!line.startsWith(FILE_PREFIX)) continue
    if (files.length >= MAX_GENERATED_FILES || line.length > 176000) { rejected++; continue }
    try {
      const frame: unknown = JSON.parse(line.slice(FILE_PREFIX.length))
      if (!frame || typeof frame !== 'object' || Array.isArray(frame)) throw new Error('Invalid file frame')
      const item = frame as Record<string, unknown>
      if (Object.keys(item).length !== 2 || !validGeneratedPath(item.path)) throw new Error('Invalid file path')
      const path = item.path
      const key = path.toLowerCase()
      if ([...paths].some(p => p === key || p.startsWith(key + '/') || key.startsWith(p + '/'))) throw new Error('Conflicting path')
      const bytes = decodeFileBase64(item.base64)
      if (total + bytes.length > MAX_GENERATED_TOTAL_BYTES) throw new Error('File total exceeded')
      let kind: GeneratedFile['kind']
      if (/\.csv$/i.test(path)) { decodeUtf8File(bytes); kind = 'csv' }
      else if (/\.(parquet|pqt)$/i.test(path) && isParquetContainer(bytes)) kind = 'parquet'
      else if (/\.png$/i.test(path)) { decodeResearchPng(item.base64); kind = 'png' }
      else throw new Error('Unsupported file or invalid signature')
      paths.add(key)
      total += bytes.length
      files.push({ path, bytes, kind })
    } catch { rejected++ }
  }
  return { files: files.sort((a,b) => a.path.localeCompare(b.path)), rejected }
}
export async function readGeneratedFiles(result: ExecutionResult,
  getPage: (after: number, signal: AbortSignal) => Promise<ExecutionEventPage>,
  signal: AbortSignal) {
  if (result.state !== 'SUCCEEDED') throw new Error('Only successful runs publish generated files.')
  return parseGeneratedFiles(await readResearchStdout(result, getPage, signal))
}
export function downloadGeneratedFile(file: GeneratedFile, originalCsv = false): void {
  const name = file.path.split('/').at(-1)!
  if (file.kind === 'csv' && !originalCsv) {
    const { rows } = decodeResearchCsv(bytesToBase64(file.bytes))
    downloadResearchBlob(new Blob([safeSpreadsheetCsv(rows)], { type: 'text/csv;charset=utf-8' }), name)
  } else {
    downloadResearchBlob(new Blob([file.bytes], { type: 'application/octet-stream' }),
      file.kind === 'csv' ? name + '.txt' : name)
  }
}

// Binary files use an explicit sidecar, not a silently changed source archive.
export const MAX_IMPORTED_FILE_BYTES = 1024 * 1024
export type ImportedFile = { name: string; content: string }
export function prepareProjectInput(name: string, bytes: Uint8Array): ImportedFile {
  if (bytes.length > MAX_IMPORTED_FILE_BYTES || !validGeneratedPath(name) || name.includes('/')) throw new Error('Unsupported filename or file exceeds 1 MiB.')
  if (/\.(parquet|pqt)$/i.test(name)) {
    if (!isParquetContainer(bytes)) throw new Error('Invalid Parquet container signature.')
    return { name: name + '.qdb64', content: bytesToBase64(bytes) + '\n' }
  }
  if (!/\.(csv|py|txt|json|md)$/i.test(name)) throw new Error('Only CSV, Python, JSON, Markdown, text and Parquet are supported.')
  return { name, content: decodeUtf8File(bytes) }
}

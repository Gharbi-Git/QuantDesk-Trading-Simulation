// A script may explicitly publish bounded text CSV through the stdout preview
// protocol. It is not a filesystem artifact, and is never interpreted as HTML.
export const MAX_CSV_BYTES = 128 * 1024
export const MAX_CSV_ROWS = 2001 // including header
export const MAX_CSV_COLUMNS = 32

export function decodeResearchCsv(value: unknown): { bytes: Uint8Array<ArrayBuffer>; rows: string[][] } {
  if (typeof value !== 'string' || value.length > Math.ceil(MAX_CSV_BYTES / 3) * 4 ||
      !/^[A-Za-z0-9+/]+={0,2}$/.test(value)) throw new Error('Invalid CSV encoding')
  const raw = atob(value)
  if (btoa(raw) !== value || raw.length > MAX_CSV_BYTES) throw new Error('CSV too large or invalid')
  const bytes = Uint8Array.from(raw, c => c.charCodeAt(0))
  const text = new TextDecoder('utf-8', { fatal: true }).decode(bytes)
  if (/[\u0000-\u0008\u000b\u000c\u000e-\u001f\u007f]/.test(text)) throw new Error('Invalid CSV control character')
  const rows: string[][] = []
  let row: string[] = [], cell = '', quoted = false, closed = false
  const pushCell = () => {
    if (row.length >= MAX_CSV_COLUMNS || cell.length > 4096) throw new Error('CSV cell or column limit exceeded')
    row.push(cell); cell = ''; closed = false
  }
  const pushRow = () => {
    pushCell()
    if (rows.length >= MAX_CSV_ROWS || (rows.length && row.length !== rows[0].length)) throw new Error('CSV row limit or shape')
    rows.push(row); row = []
  }
  for (let i = 0; i < text.length; i++) {
    const c = text[i]
    if (quoted) {
      if (c === '"' && text[i+1] === '"') { cell += '"'; i++ }
      else if (c === '"') { quoted = false; closed = true }
      else cell += c
    } else if (c === ',') pushCell()
    else if (c === '\r' || c === '\n') {
      if (c === '\r' && text[i+1] === '\n') i++
      pushRow()
    } else if (closed) throw new Error('Invalid characters after quoted CSV cell')
    else if (c === '"') {
      if (cell.length) throw new Error('Invalid CSV quote')
      quoted = true
    } else cell += c
    if (cell.length > 4096) throw new Error('CSV cell limit exceeded')
  }
  if (quoted) throw new Error('Unterminated CSV quote')
  if (cell.length || row.length || closed) pushRow()
  if (!rows.length || rows[0].some(c => !c.trim())) throw new Error('CSV requires a header row')
  return { bytes, rows }
}

export function safeSpreadsheetCsv(rows: readonly (readonly string[])[]): string {
  return rows.map(row => row.map(cell => {
    // Neutralize formulas in spreadsheet applications. Original bytes are
    // available separately via an explicitly labelled raw download.
    const number = /^-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?(?:[eE][+-]?[0-9]+)?$/.test(cell)
    const safe = (!number && /^[\s\uFEFF]*[=+@-]/.test(cell)) || /^[\t\r\n]/.test(cell) ? "'" + cell : cell
    return '"' + safe.replace(/"/g, '""') + '"'
  }).join(',')).join('\r\n') + '\r\n'
}

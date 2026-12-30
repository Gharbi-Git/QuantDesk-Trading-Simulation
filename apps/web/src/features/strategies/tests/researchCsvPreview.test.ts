import { describe, expect, it } from 'vitest'
import { decodeResearchCsv, safeSpreadsheetCsv } from '../types/researchCsvPreview'
import { decodeResearchPlot, parseResearchPlots } from '../types/researchPlots'
import { PLOT_PREFIX } from '../types/researchConsolePresentation'

const encode = (value: string) => btoa(String.fromCharCode(...new TextEncoder().encode(value)))
describe('bounded CSV preview evidence', () => {
  it('preserves UTF-8, commas, CRLF and quoted multiline cells', () => {
    const csv = 'Name,Value\r\n"é, USD","a""b\nc"\r\n'
    const decoded = decodeResearchCsv(encode(csv))
    expect(decoded.rows).toEqual([['Name','Value'],['é, USD','a"b\nc']])
    expect(new TextDecoder().decode(decoded.bytes)).toBe(csv)
  })
  it.each(['a,b\nx', 'a,b\n"unterminated,b', 'a,b\n"a"bad,b', ',b\n1,2', 'a\n\0', 'a\n'+ 'x'.repeat(4097)])('rejects malformed CSV: %s', value => {
    expect(() => decodeResearchCsv(encode(value))).toThrow()
  })
  it('rejects excessive rows, columns, and invalid UTF-8 or base64', () => {
    expect(() => decodeResearchCsv(encode('a\n'+'x\n'.repeat(2001)))).toThrow()
    expect(() => decodeResearchCsv(encode(Array.from({length:33},()=> 'a').join(',')))).toThrow()
    expect(() => decodeResearchCsv('/w==')).toThrow()
    expect(() => decodeResearchCsv('abcd!')).toThrow()
  })
  it('neutralizes spreadsheet formulas without altering displayed source cells', () => {
    expect(safeSpreadsheetCsv([['Header'],['=1+1'],[' @SUM(A1)'],['-0.12'],['normal']]))
      .toBe('"Header"\r\n"\'=1+1"\r\n"\' @SUM(A1)"\r\n"-0.12"\r\n"normal"\r\n')
  })
  it('supports mixed existing plots and CSV in the same bounded protocol', () => {
    const frame = { kind:'csv', title:'Research table', base64:encode('x,y\n1,2\n') }
    const result = parseResearchPlots(PLOT_PREFIX+JSON.stringify(frame)+'\n')
    expect(result.rejected).toBe(0)
    expect(result.plots[0]).toEqual(decodeResearchPlot(frame))
  })
})

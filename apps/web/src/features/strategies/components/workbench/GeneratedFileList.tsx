import { useMemo, useState } from 'react'
import { Download, FileSpreadsheet, FileImage, File, FolderInput } from 'lucide-react'
import { bytesToBase64, downloadGeneratedFile } from '../../types/researchGeneratedFiles'
import type { GeneratedFile } from '../../types/researchGeneratedFiles'
import { decodeResearchCsv } from '../../types/researchCsvPreview'
import './generated-files.css'

function GeneratedFileRow({ file, onImport }: { file: GeneratedFile; onImport?: (file: GeneratedFile) => void }) {
  const [error, setError] = useState('')
  const rows = useMemo(() => {
    if (file.kind !== 'csv') return null
    try { return decodeResearchCsv(bytesToBase64(file.bytes)).rows }
    catch { return null }
  }, [file])
  const Icon = file.kind === 'csv' ? FileSpreadsheet : file.kind === 'png' ? FileImage : File
  function download(original = false) {
    try { downloadGeneratedFile(file, original); setError('') }
    catch (reason) { setError(reason instanceof Error ? reason.message : 'Download unavailable.') }
  }
  return <div className="rs-generated-file">
    <div className="rs-generated-file-heading">
      <Icon size={16} aria-hidden="true"/>
      <div><strong title={file.path}>{file.path}</strong><small>{file.kind.toUpperCase()} · {file.bytes.length.toLocaleString()} bytes</small></div>
    </div>
    <div className="rs-generated-actions">
      <button type="button" className="rs-evidence-button" onClick={()=>download()} disabled={file.kind==='csv'&&!rows}><Download size={13}/>{file.kind==='csv'?'Safe CSV':'Download'}</button>
      {file.kind==='csv'&&<button type="button" className="rs-evidence-button" onClick={()=>download(true)}>Original (.txt)</button>}
      {onImport&&file.kind!=='png'&&<button type="button" className="rs-evidence-button" onClick={()=>onImport(file)}><FolderInput size={13}/>Copy to project</button>}
    </div>
    {rows&&<details><summary>Preview {rows.length-1} rows</summary>
      <div className="rs-generated-table"><table><thead><tr>{rows[0].map((c,i)=><th key={i}>{c}</th>)}</tr></thead>
      <tbody>{rows.slice(1,21).map((row,i)=><tr key={i}>{row.map((c,j)=><td key={j}>{c}</td>)}</tr>)}</tbody></table></div>
      {rows.length>21&&<small>First 20 rows; download for the complete CSV.</small>}
    </details>}
    {file.kind==='csv'&&!rows&&<small>CSV preview exceeds supported shape. Original text is available.</small>}
    {file.kind==='parquet'&&<small>Parquet container signature checked; inspect contents in Python with PyArrow.</small>}
    {error&&<small role="alert">{error}</small>}
  </div>
}
export function GeneratedFileList({files,rejected=0,onImport}:{files:GeneratedFile[];rejected?:number;onImport?:(file:GeneratedFile)=>void}) {
  return <div className="rs-generated-files">
    {!files.length&&<p className="rs-output-muted">No supported generated file exports found.</p>}
    {rejected>0&&<small role="status">{rejected} invalid, conflicting or oversized file frame(s) omitted.</small>}
    {files.map(file=><GeneratedFileRow key={file.path} file={file} onImport={onImport}/>)}
  </div>
}

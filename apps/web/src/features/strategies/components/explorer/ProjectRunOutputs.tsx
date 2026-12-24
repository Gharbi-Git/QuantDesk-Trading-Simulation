import { useEffect, useState } from 'react'
import type { ExecutionHistoryEntry } from '../../api/researchExecutionContracts'
import { researchExecutionApi } from '../../api/researchExecutionApi'
import { readGeneratedFiles } from '../../types/researchGeneratedFiles'
import type { GeneratedFile } from '../../types/researchGeneratedFiles'
import { GeneratedFileList } from '../workbench/GeneratedFileList'

type OutputResult = { files: GeneratedFile[]; rejected: number }
const TIMEOUT_MS = 30000

export function ProjectRunOutputs({ projectId, latestResultId, onImport }: {
  projectId: string; latestResultId?: string; onImport: (file: GeneratedFile) => void
}) {
  const [open, setOpen] = useState(false)
  const [runs, setRuns] = useState<ExecutionHistoryEntry[]>([])
  const [selected, setSelected] = useState('')
  const [attempt, setAttempt] = useState(0)
  const [historyError, setHistoryError] = useState('')
  const [fileError, setFileError] = useState('')
  const [loadingHistory, setLoadingHistory] = useState(false)
  const [loadingFiles, setLoadingFiles] = useState(false)
  const [output, setOutput] = useState<(OutputResult & { executionId: string; resultId: string }) | null>(null)

  useEffect(() => {
    if (!open) return
    const ctrl = new AbortController()
    let disposed = false
    const timer = window.setTimeout(()=>ctrl.abort(), TIMEOUT_MS)
    setLoadingHistory(true); setHistoryError('')
    researchExecutionApi.listProjectExecutions(projectId, { limit: 50 }, ctrl.signal).then(history => {
      if (disposed) return
      const successful = history.filter(run=>run.status.state==='SUCCEEDED'&&run.status.resultId)
      setRuns(successful)
      setSelected(old => {
        const newest = successful.find(run=>run.status.resultId===latestResultId)
        if (newest) return newest.status.executionId
        return successful.some(run=>run.status.executionId===old)?old:successful[0]?.status.executionId??''
      })
    }).catch(reason => {
      if (!disposed) { setRuns([]); setSelected(''); setHistoryError(ctrl.signal.aborted?'History request timed out.':reason instanceof Error?reason.message:'History unavailable.') }
    }).finally(()=>{window.clearTimeout(timer);if(!disposed)setLoadingHistory(false)})
    return ()=>{disposed=true;window.clearTimeout(timer);ctrl.abort()}
  }, [open, projectId, latestResultId, attempt])

  const selectedRun = runs.find(run=>run.status.executionId===selected)
  const expectedResult = selectedRun?.status.resultId
  const expectedRevision = selectedRun?.revisionId
  useEffect(() => {
    setOutput(null); setFileError(''); setLoadingFiles(false)
    if (!open || !selected || !expectedResult || !expectedRevision) return
    const ctrl = new AbortController(); let disposed = false
    const timer = window.setTimeout(()=>ctrl.abort(),TIMEOUT_MS)
    setLoadingFiles(true)
    async function load() {
      const result = await researchExecutionApi.getExecutionResult(selected, ctrl.signal)
      if (result.resultId !== expectedResult || result.reproducibility.source.projectId !== projectId
        || result.reproducibility.source.revisionId !== expectedRevision)
        throw new Error('Execution result identity changed.')
      return readGeneratedFiles(result,
        (afterSequence,signal)=>researchExecutionApi.getExecutionEvents(selected,{afterSequence,limit:16},signal),
        ctrl.signal)
    }
    load().then(value=>{if(!disposed)setOutput({...value,executionId:selected,resultId:expectedResult!})})
      .catch(reason=>{if(!disposed)setFileError(ctrl.signal.aborted?'File evidence request timed out.':reason instanceof Error?reason.message:'File evidence unavailable.')})
      .finally(()=>{window.clearTimeout(timer);if(!disposed)setLoadingFiles(false)})
    return ()=>{disposed=true;window.clearTimeout(timer);ctrl.abort()}
  }, [open, projectId, selected, expectedResult, expectedRevision, attempt])
  return <details className="rs-run-outputs" open={open} onToggle={event=>setOpen(event.currentTarget.open)}>
    <summary>Run outputs</summary>
    <div className="rs-run-outputs-controls">
      <small>Generated exports from complete successful runs. Original revisions are unchanged.</small>
      <button type="button" className="rs-evidence-button" disabled={loadingHistory||loadingFiles} onClick={()=>setAttempt(n=>n+1)}>Refresh outputs</button>
      {loadingHistory&&<small role="status">Loading run history…</small>}
      {historyError&&<small role="alert">{historyError}</small>}
      {!!runs.length&&<label><small>Successful run (latest 50 executions)</small>
        <select aria-label="Run outputs execution" value={selected} onChange={event=>{setOutput(null);setSelected(event.target.value)}}>
          {runs.map(run=><option key={run.status.executionId} value={run.status.executionId}>{run.entryPointPath} · {new Date(run.status.submittedAt).toLocaleString()}</option>)}
        </select>
      </label>}
      {!loadingHistory&&!historyError&&!runs.length&&<small>No successful runs in the latest 50 executions.</small>}
      {loadingFiles&&<small role="status">Reading file evidence…</small>}
      {fileError&&<small role="alert">{fileError}</small>}
      {output&&output.executionId===selected&&output.resultId===expectedResult&&!loadingHistory&&!loadingFiles&&<GeneratedFileList {...output} onImport={onImport}/>}
    </div>
  </details>
}

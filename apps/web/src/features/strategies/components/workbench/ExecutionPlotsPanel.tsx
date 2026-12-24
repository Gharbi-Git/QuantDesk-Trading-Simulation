import { useContext, useEffect, useRef, useState } from 'react'
import type { ExecutionResult } from '../../api/researchExecutionEvidence'
import { researchExecutionApi } from '../../api/researchExecutionApi'
import { canReadResearchPlots, parseResearchPlots, readResearchStdout } from '../../types/researchPlots'
import type { ResearchCsvPlot, ResearchLinePlot, ResearchPlot, ResearchPngPlot } from '../../types/researchPlots'
import { safeSpreadsheetCsv } from '../../types/researchCsvPreview'
import { downloadResearchBlob } from '../../types/researchDownload'
import { ResearchThemeContext } from '../settings/ResearchThemeContext'
import './execution-plots-panel.css'
import { parseGeneratedFiles } from '../../types/researchGeneratedFiles'
import { GeneratedFileList } from './GeneratedFileList'

const colors = ['#c49a59', '#61aebf', '#9ac89e', '#c492c7']
const lightColors = ['#916016', '#166d89', '#317349', '#9451a2']
function csvCell(value: string | number): string {
  const text = String(value)
  const safe = typeof value === 'string' && /^[\s\uFEFF]*[=+@-]/.test(text) ? "'" + text : text
  return '"' + safe.replace(/"/g, '""') + '"'
}

function DataTable({ rows }: { rows: string[][] }) {
  const [page, setPage] = useState(0)
  const size = 50
  const count = Math.max(0, rows.length - 1)
  const start = page * size
  return <>
    <div className="rs-plot-table"><table>
      <thead><tr>{rows[0]?.map((cell,i) => <th key={i}>{cell}</th>)}</tr></thead>
      <tbody>{rows.slice(start+1, start+size+1).map((row,i) => <tr key={start+i}>
        {row.map((cell,j) => <td key={j}>{cell}</td>)}
      </tr>)}</tbody>
    </table></div>
    <div className="rs-plot-actions">
      <span className="rs-output-muted">{count ? start+1 : 0}–{Math.min(count,start+size)} of {count} rows</span>
      <button type="button" className="rs-evidence-button" disabled={page===0} onClick={() => setPage(n=>n-1)}>Previous</button>
      <button type="button" className="rs-evidence-button" disabled={start+size>=count} onClick={() => setPage(n=>n+1)}>Next</button>
    </div>
  </>
}

function LinePlot({ plot, index }: { plot: ResearchLinePlot; index: number }) {
  const canvas = useRef<HTMLCanvasElement>(null)
  const [point, setPoint] = useState<number | null>(null)
  const [hidden, setHidden] = useState<string[]>([])
  const theme = useContext(ResearchThemeContext).theme
  const palette = theme === 'light' ? lightColors : colors
  useEffect(() => {
    const el = canvas.current
    const ctx = el?.getContext('2d')
    if (!ctx || !el) return
    const css = getComputedStyle(el)
    const bg = css.getPropertyValue('--rs-background').trim() || '#09080d'
    const fg = css.getPropertyValue('--rs-text').trim() || '#f5efe9'
    const grid = css.getPropertyValue('--rs-border').trim() || '#3d303b'
    const width = 960, height = 420, left = 105, top = 30, right = 920, bottom = 340
    const visible = plot.series.filter(s => !hidden.includes(s.name))
    const values = visible.flatMap(s => s.values)
    if (!values.length) return
    let min = Math.min(...values), max = Math.max(...values)
    if (min === max) { const pad = Math.max(Math.abs(min) * .1, 1e-100); min -= pad; max += pad }
    const x = (i: number) => left + (right-left)*i/(plot.x.length-1)
    const y = (v: number) => bottom - (bottom-top)*(v-min)/(max-min)
    ctx.fillStyle = bg; ctx.fillRect(0,0,width,height)
    ctx.font = '13px system-ui,sans-serif'; ctx.lineWidth = 1; ctx.textAlign = 'right'
    for (let tick=0; tick<=5; tick++) {
      const v=min+(max-min)*tick/5, py=y(v)
      ctx.strokeStyle=grid; ctx.beginPath(); ctx.moveTo(left,py); ctx.lineTo(right,py); ctx.stroke()
      ctx.fillStyle=fg; ctx.fillText(Number(v.toPrecision(5)).toString(),left-9,py+4,85)
    }
    ctx.strokeStyle=grid; ctx.beginPath(); ctx.moveTo(left,top); ctx.lineTo(left,bottom); ctx.lineTo(right,bottom); ctx.stroke()
    ctx.textAlign='center'
    const ticks=Math.min(6,plot.x.length)
    for(let i=0;i<ticks;i++){ const p=Math.round((plot.x.length-1)*i/(ticks-1)); ctx.fillStyle=fg; ctx.fillText(plot.x[p].slice(0,18),x(p),bottom+20,120) }
    ctx.fillText(plot.xLabel,(left+right)/2,bottom+50,right-left)
    ctx.save();ctx.translate(20,(top+bottom)/2);ctx.rotate(-Math.PI/2);ctx.fillText(plot.yLabel,0,0,bottom-top);ctx.restore()
    plot.series.forEach((s,i)=>{
      if(hidden.includes(s.name)) return
      ctx.strokeStyle=palette[i];ctx.lineWidth=2.5;ctx.beginPath()
      s.values.forEach((v,j)=>{if(j===0)ctx.moveTo(x(j),y(v));else ctx.lineTo(x(j),y(v))})
      ctx.stroke()
    })
    if(point!==null){
      ctx.strokeStyle=fg;ctx.lineWidth=1;ctx.setLineDash([3,4]);ctx.beginPath();ctx.moveTo(x(point),top);ctx.lineTo(x(point),bottom);ctx.stroke();ctx.setLineDash([])
      plot.series.forEach((s,i)=>{if(hidden.includes(s.name))return;ctx.fillStyle=palette[i];ctx.beginPath();ctx.arc(x(point),y(s.values[point]),4,0,Math.PI*2);ctx.fill()})
    }
  }, [plot,point,hidden,palette])
  const rows = [[plot.xLabel,...plot.series.map(s=>s.name)], ...plot.x.map((label,n)=>[label,...plot.series.map(s=>String(s.values[n]))])]
  return <article className="rs-plot-card">
    <h4>{plot.title}</h4>
    <div className="rs-plot-legend">{plot.series.map((s,i)=><button className="rs-evidence-button" key={s.name} type="button" aria-pressed={!hidden.includes(s.name)} onClick={()=>setHidden(old=>old.includes(s.name)?old.filter(n=>n!==s.name):old.length<plot.series.length-1?[...old,s.name]:old)}><i style={{backgroundColor:palette[i]}}/>{s.name}</button>)}</div>
    <canvas ref={canvas} width={960} height={420} role="img" aria-label={'Line chart: '+plot.title}
      onPointerMove={event=>{const r=event.currentTarget.getBoundingClientRect(); if(r.width>0)setPoint(Math.max(0,Math.min(plot.x.length-1,Math.round(((event.clientX-r.left)/r.width*960-105)/815*(plot.x.length-1)))))}} onPointerLeave={()=>setPoint(null)}/>
    <label className="rs-plot-inspect">Inspect point <input aria-label="Chart data point" type="range" min={0} max={plot.x.length-1} value={point??0} onChange={e=>setPoint(Number(e.target.value))}/></label>
    {point!==null && <div className="rs-point-values"><strong>{plot.x[point]}</strong>{plot.series.filter(s=>!hidden.includes(s.name)).map(s=><span key={s.name}>{s.name}: {s.values[point]}</span>)}</div>}
    <div className="rs-plot-actions">
      <button className="rs-evidence-button" type="button" onClick={()=>canvas.current?.toBlob(blob=>{if(blob)downloadResearchBlob(blob,'plot-'+index+'.png')},'image/png')}>Download PNG</button>
      <button className="rs-evidence-button" type="button" onClick={()=>{
        const data=[[plot.xLabel,...plot.series.map(s=>s.name)],...plot.x.map((label,n)=>[label,...plot.series.map(s=>s.values[n])])]
        downloadResearchBlob(new Blob([data.map(row=>row.map(csvCell).join(',')).join('\r\n')+'\r\n'],{type:'text/csv;charset=utf-8'}),'plot-'+index+'.csv')
      }}>Download CSV</button>
    </div>
    <details><summary>Inspect chart data ({plot.x.length} rows)</summary><DataTable rows={rows}/></details>
  </article>
}

function PngPlot({ plot, index }: { plot: ResearchPngPlot; index: number }) {
  const [url,setUrl]=useState('')
  const [failed,setFailed]=useState(false)
  const [actual,setActual]=useState(false)
  useEffect(()=>{
    const source=URL.createObjectURL(new Blob([plot.bytes],{type:'image/png'}))
    setUrl(source);setFailed(false)
    return ()=>URL.revokeObjectURL(source)
  },[plot])
  return <article className="rs-plot-card">
    <div className="rs-result-heading"><h4>{plot.title}</h4><button type="button" className="rs-evidence-button" aria-pressed={actual} onClick={()=>setActual(v=>!v)}>{actual?'Fit image':'Original size'}</button></div>
    {failed?<p role="alert">This PNG could not be decoded by the browser.</p>:url&&<div className="rs-plot-image" data-actual={actual}><img src={url} alt={plot.title||'Script-generated PNG'} onError={()=>setFailed(true)}/></div>}
    <div className="rs-plot-actions"><button type="button" className="rs-evidence-button" disabled={failed||!url} onClick={()=>downloadResearchBlob(new Blob([plot.bytes],{type:'image/png'}),'plot-'+index+'.png')}>Download original PNG</button></div>
  </article>
}

function CsvPreview({ plot,index }: {plot:ResearchCsvPlot;index:number}) {
  return <article className="rs-plot-card">
    <h4>{plot.title}</h4>
    <p className="rs-output-muted">{plot.rows.length-1} rows · {plot.rows[0].length} columns</p>
    <DataTable rows={plot.rows}/>
    <div className="rs-plot-actions">
      <button className="rs-evidence-button" type="button" onClick={()=>downloadResearchBlob(new Blob([safeSpreadsheetCsv(plot.rows)],{type:'text/csv;charset=utf-8'}),'table-'+index+'.csv')}>Download spreadsheet-safe CSV</button>
      <button className="rs-evidence-button" type="button" onClick={()=>downloadResearchBlob(new Blob([plot.bytes],{type:'text/plain;charset=utf-8'}),'table-'+index+'-original.txt')}>Download original CSV bytes (.txt)</button>
    </div>
  </article>
}

export function ExecutionPlotsPanel({result,active=true}:{result:ExecutionResult;active?:boolean}) {
  const [attempt,setAttempt]=useState(1)
  const [state,setState]=useState<'idle'|'loading'|'ready'|'error'>('idle')
  const [plots,setPlots]=useState<ResearchPlot[]>([])
  const [generated,setGenerated]=useState<ReturnType<typeof parseGeneratedFiles>>({files:[],rejected:0})
  const [selected,setSelected]=useState(0)
  const [rejected,setRejected]=useState(0)
  const [error,setError]=useState('')
  const eligible=canReadResearchPlots(result) && result.output.stdout.capturedBytes>0
  const completedAttempt=useRef(0)
  useEffect(()=>{
    if(!active||!eligible||completedAttempt.current===attempt)return
    const controller=new AbortController();let disposed=false
    setState('loading');setError('')
    const timer=window.setTimeout(()=>controller.abort(),30000)
    readResearchStdout(result,(afterSequence,signal)=>researchExecutionApi.getExecutionEvents(result.executionId,{afterSequence,limit:16},signal),controller.signal).then(stdout=>{
      const value=parseResearchPlots(stdout)
      const files=result.state==='SUCCEEDED'&&!result.workspacePublication?parseGeneratedFiles(stdout):{files:[],rejected:0}
      if(!disposed){completedAttempt.current=attempt;setPlots(value.plots);setGenerated(files);setSelected(0);setRejected(value.rejected);setState('ready')}
    }).catch(reason=>{
      if(!disposed){completedAttempt.current=attempt;setError(controller.signal.aborted?'Evidence request timed out.':reason instanceof Error?reason.message:'Preview evidence unavailable.');setState('error')}
    }).finally(()=>window.clearTimeout(timer))
    return()=>{disposed=true;window.clearTimeout(timer);controller.abort()}
  },[active,attempt,eligible,result])
  const plot=plots[selected]
  if (result.workspacePublication && (!eligible || (state === "ready" && plots.length === 0 && rejected === 0))) return null
  return <section className="rs-result-section rs-execution-plots">
    <div className="rs-result-heading"><h3>Charts & tables</h3>{eligible&&state!=='idle'&&<button className="rs-evidence-button" type="button" disabled={state==='loading'} onClick={()=>setAttempt(n=>n+1)}>{state==='loading'?'Reading evidence…':'Reload previews'}</button>}</div>
    <p className="rs-output-muted">Explicit script previews from verified captured stdout, not native filesystem artifacts.</p>
    {!eligible&&<p>No complete, bounded stdout to inspect.</p>}
    {state==='error'&&<p role="alert">{error}</p>}
    {state==='ready'&&<>
      {rejected>0&&<p role="status">{rejected} invalid or oversized frame(s) omitted.</p>}
      {!plots.length&&<p>No supported chart or CSV frames were captured.</p>}
      {!!plots.length&&<div className="rs-preview-select" role="group" aria-label="Preview selection">{plots.map((p,i)=><button key={i} className="rs-evidence-button" type="button" aria-pressed={selected===i} onClick={()=>setSelected(i)}>{p.kind==='csv'?'Table':'Chart'} {i+1} · {p.title}</button>)}</div>}
      {result.state==='SUCCEEDED'&&!result.workspacePublication&&<section className="rs-result-section"><h3>Generated files</h3><GeneratedFileList {...generated}/></section>}
      {plot&&(plot.kind==='line'?<LinePlot key={selected} plot={plot} index={selected+1}/>:plot.kind==='png'?<PngPlot key={selected} plot={plot} index={selected+1}/>:<CsvPreview key={selected} plot={plot} index={selected+1}/>)}
    </>}
  </section>
}

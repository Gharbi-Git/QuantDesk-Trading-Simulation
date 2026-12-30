import { useEffect,useRef,useState } from 'react'
import type { MouseEvent as ReactMouseEvent } from 'react'
import { money,type Session } from './simulationApi'
import { aggregateCandles,bucketTrades,viewport } from './simulationChartModel'
import { sma,ema } from '../arena/api/technicalAnalysis'

type Point={step:number;price:number}
type Tool='Inspect'|'Trend'|'Horizontal'|'Highlight'|'Text'
type Drawing={kind:Exclude<Tool,'Inspect'>;a:Point;b?:Point;text?:string}
export function SimulationChart({session,initialMode='Candles',initialInterval=1,initialIndicator='Off',onInspect}:{session:Session;initialMode?:'Candles'|'Reference';initialInterval?:number;initialIndicator?:'Off'|'SMA'|'EMA';onInspect:(step:number,interval:number)=>void}){
  const [mode,setMode]=useState(initialMode),[interval,setIntervalSize]=useState(initialInterval),[indicator,setIndicator]=useState(initialIndicator)
  const [width,setWidth]=useState(60),[offset,setOffset]=useState(0),[hover,setHover]=useState<Point|null>(null),[pin,setPin]=useState<Point|null>(null)
  const [tool,setTool]=useState<Tool>('Inspect'),[pending,setPending]=useState<Point|null>(null),[drawings,setDrawings]=useState<Drawing[]>([]),[note,setNote]=useState(''),[expanded,setExpanded]=useState(false)
  const plot=useRef<HTMLDivElement>(null),svg=useRef<SVGSVGElement>(null)
  const [size,setSize]=useState({w:700,h:300})
  useEffect(()=>{const el=plot.current;if(!el)return;const observer=new ResizeObserver(entries=>{const r=entries[0].contentRect;if(r.width>0&&r.height>0)setSize({w:Math.max(180,r.width),h:Math.max(160,r.height)})});observer.observe(el);return()=>observer.disconnect()},[])
  useEffect(()=>{function escape(e:KeyboardEvent){if(e.key==='Escape'){setExpanded(false);setPending(null);setTool('Inspect')}}window.addEventListener('keydown',escape);return()=>window.removeEventListener('keydown',escape)},[])
  const all=aggregateCandles(session.candles??[],interval),last=session.step,{start,end}=viewport(last,width,offset)
  const firstBucket=Math.floor(start/interval)*interval,visible=all.filter(c=>c.step>=firstBucket&&c.step<=end),history=session.history.filter(h=>h.step>=start&&h.step<=end)
  // Moving averages use observed trade closes (not a filled-in reference series).
  const averages=indicator==='Off'?[]:indicator==='SMA'?sma(all.map(c=>c.close),5):ema(all.map(c=>c.close),5)
  const avg=all.flatMap((c,i)=>averages[i]!=null&&c.step>=firstBucket&&c.step<=end?[{step:c.step,price:averages[i]!}]:[])
  const values=[...history.map(h=>h.price),...(mode==='Candles'?visible.flatMap(c=>[c.low,c.high]):[]),...(mode==='Candles'?avg.map(a=>a.price):[])]
  const low=values.length?Math.min(...values):session.reference,high=values.length?Math.max(...values):session.reference,pad=Math.max(.03,(high-low)*.12),min=low-pad,max=high+pad
  const W=size.w,H=size.h,L=8,R=W-67,T=12,B=H-65,volBase=H-23,volTop=B+12
  const span=Math.max(1,end-firstBucket+1),x=(s:number)=>L+(s-firstBucket+.5)/(span)*(R-L),y=(p:number)=>T+(max-p)/(max-min)*(B-T)
  const candleWidth=Math.max(2,Math.min(18,(R-L)/span*interval*.65)),maxVol=Math.max(1,...visible.map(c=>c.volume))
  const path=(points:Point[])=>points.map((h,i)=>`${i?'L':'M'}${x(h.step)} ${y(h.price)}`).join(' ')
  const chosen=pin??hover,chosenBucket=chosen?Math.floor(chosen.step/interval)*interval:null,selected=all.find(c=>c.step===chosenBucket)
  const ref=chosen?session.history.find(h=>h.step===chosen.step):undefined
  const selectedTape=chosen?bucketTrades(session.tape,chosen.step,interval):[]
  const pick=(e:ReactMouseEvent<SVGSVGElement>):Point|null=>{const r=svg.current?.getBoundingClientRect();if(!r||!r.width||!r.height)return null;const px=(e.clientX-r.left)*W/r.width,py=(e.clientY-r.top)*H/r.height;if(px<L||px>R||py<T||py>B)return null;return {step:Math.max(firstBucket,Math.min(end,Math.floor(firstBucket+(px-L)/(R-L)*span))),price:max-(py-T)/(B-T)*(max-min)}}
  function click(e:ReactMouseEvent<SVGSVGElement>){const p=pick(e);if(!p)return;if(tool==='Inspect'){setPin(p);onInspect(p.step,interval);return}if(tool==='Text'){if(note.trim())setDrawings(d=>[...d,{kind:'Text',a:p,text:note.trim().slice(0,80)}]);return}if(tool==='Horizontal'){setDrawings(d=>[...d,{kind:'Horizontal',a:p}]);return}if(!pending){setPending(p);return}setDrawings(d=>[...d,{kind:tool,a:pending,b:p}]);setPending(null)}
  function chooseTool(t:Tool){setTool(t);setPending(null);setPin(null)}
  function navigate(delta:number){setOffset(o=>Math.max(0,Math.min(last,o+delta)));setPin(null);setHover(null)}
  return <section className={`sd-panel sd-chart-panel sd-pro-chart${expanded?' sd-chart-expanded':''}`}>
    <div className="sd-section-head"><div><span className="sd-eyebrow">{session.instrument} · {session.currency} · SYNTHETIC</span><h3>{money(session.reference)} <small>reference</small></h3></div><nav className="sd-chart-tabs"><select aria-label="Candle interval" value={interval} onChange={e=>{setIntervalSize(Number(e.target.value));setPin(null)}}>{[1,5,10].map(n=><option key={n} value={n}>{n}m</option>)}</select><button className={mode==='Candles'?'sd-selected':''} onClick={()=>setMode('Candles')}>Candles</button><button className={mode==='Reference'?'sd-selected':''} onClick={()=>setMode('Reference')}>Reference</button><select aria-label="Moving average indicator" value={indicator} onChange={e=>setIndicator(e.target.value as typeof indicator)}><option value="Off">Indicators</option><option value="SMA">SMA 5</option><option value="EMA">EMA 5</option></select><button onClick={()=>setExpanded(v=>!v)}>{expanded?'Restore':'Expand'}</button></nav></div>
    <div className="sd-ohlc" aria-live="off">{chosen?<>Min {chosenBucket}–{Math.min(last,chosenBucket!+interval-1)} · {selected?`O ${selected.open.toFixed(2)}  H ${selected.high.toFixed(2)}  L ${selected.low.toFixed(2)}  C ${selected.close.toFixed(2)}  V ${selected.volume}`:'No execution candle'}{ref&&` · Ref ${ref.price.toFixed(2)}`}</>:<>Hover to inspect OHLCV · Click to pin and view executions</>}</div>
    <div className="sd-chart-body"><nav className="sd-drawing-tools" aria-label="Chart tools">{([{id:'Inspect',icon:'⌖'},{id:'Trend',icon:'╱'},{id:'Horizontal',icon:'━'},{id:'Highlight',icon:'▧'},{id:'Text',icon:'T'}] as const).map(t=><button key={t.id} aria-label={t.id} title={t.id} aria-pressed={tool===t.id} className={tool===t.id?'sd-selected':''} onClick={()=>chooseTool(t.id)}>{t.icon}</button>)}<button title="Zoom in" aria-label="Zoom in" onClick={()=>setWidth(w=>Math.max(3,Math.floor(Math.min(w,last+1)/1.5)))}>＋</button><button title="Zoom out" aria-label="Zoom out" onClick={()=>setWidth(w=>Math.min(60,Math.ceil(w*1.5)))}>−</button><button title="Undo last drawing" aria-label="Undo last drawing" disabled={!drawings.length&&!pending} onClick={()=>{if(pending)setPending(null);else setDrawings(d=>d.slice(0,-1))}}>↶</button><button title="Clear drawings" aria-label="Clear drawings" disabled={!drawings.length&&!pending} onClick={()=>{setDrawings([]);setPending(null)}}>⌫</button></nav>
    <div className="sd-plot" ref={plot}><svg ref={svg} viewBox={`0 0 ${W} ${H}`} className="sd-interactive-svg" role="img" aria-label="Simulated execution chart" onMouseMove={e=>setHover(pick(e))} onMouseLeave={()=>setHover(null)} onClick={click}>
    <defs><clipPath id={`sd-plot-${session.id}`}><rect x={L} y={T} width={R-L} height={B-T}/></clipPath></defs>
    {Array.from({length:6},(_,i)=>i/5).map(f=><g key={f}><path d={`M${L} ${T+(B-T)*f} H${R}`} stroke="#34363a"/><text x={R+6} y={T+(B-T)*f+4}>{(max-(max-min)*f).toFixed(2)}</text></g>)}
    {[...new Set(Array.from({length:6},(_,i)=>Math.round(firstBucket+(end-firstBucket)*i/5)))].map(s=><g key={s}><path d={`M${x(s)} ${T} V${volBase}`} stroke="#292b2e"/><text x={x(s)} y={H-6} textAnchor="middle">{s}m</text></g>)}
    <g clipPath={`url(#sd-plot-${session.id})`}><path d={path(history)} stroke="#d9bd83" strokeWidth={mode==='Reference'?2:1} strokeDasharray={mode==='Candles'?'4 4':undefined} fill="none"/>{history.length===1&&<circle cx={x(history[0].step)} cy={y(history[0].price)} r="2" fill="#d9bd83"/>}
    {mode==='Candles'&&visible.map(c=>{const color=c.close>=c.open?'#25ae85':'#e05260';return <g key={c.step}><path d={`M${x(c.step)} ${y(c.high)} V${y(c.low)}`} stroke={color} strokeWidth="1.2"/><rect x={x(c.step)-candleWidth/2} y={y(Math.max(c.open,c.close))} width={candleWidth} height={Math.max(1.5,Math.abs(y(c.open)-y(c.close)))} fill={color}/></g>})}
    {mode==='Candles'&&indicator!=='Off'&&<path d={path(avg)} stroke="#a9b7e1" strokeWidth="1.4" fill="none"/>}
    {drawings.map((d,i)=><g key={i}>{d.kind==='Horizontal'?<path d={`M${L} ${y(d.a.price)} H${R}`} stroke="#d9bd83" strokeDasharray="5 3"/>:d.kind==='Text'?<text x={x(d.a.step)} y={y(d.a.price)} style={{fill:'#f6f4ee',fontSize:12}}>{d.text}</text>:d.b&&(d.kind==='Trend'?<path d={`M${x(d.a.step)} ${y(d.a.price)} L${x(d.b.step)} ${y(d.b.price)}`} stroke="#d9bd83" strokeWidth="2"/>:<rect x={Math.min(x(d.a.step),x(d.b.step))} y={Math.min(y(d.a.price),y(d.b.price))} width={Math.abs(x(d.a.step)-x(d.b.step))} height={Math.abs(y(d.a.price)-y(d.b.price))} fill="#d9bd83" fillOpacity=".17" stroke="#d9bd83"/>)}</g>)}
    {pending&&<circle cx={x(pending.step)} cy={y(pending.price)} r="4" fill="#d9bd83"/>}
    {chosen&&chosen.step>=firstBucket&&chosen.step<=end&&<g><path d={`M${x(chosen.step)} ${T} V${B} M${L} ${y(chosen.price)} H${R}`} stroke="#b5b7bc" strokeDasharray="3 3"/></g>}</g>
    <path d={`M${L} ${B+6} H${R}`} stroke="#424448"/><text x={L} y={B+17}>Vol</text>{visible.map(c=><rect key={c.step} x={x(c.step)-candleWidth/2} y={volBase-(volBase-volTop)*c.volume/maxVol} width={candleWidth} height={(volBase-volTop)*c.volume/maxVol} fill={c.close>=c.open?'#25ae85':'#e05260'} opacity=".65"/>)}
    </svg></div></div>
    <div className="sd-chart-footer"><button onClick={()=>navigate(Math.max(1,Math.floor(width/2)))} disabled={start===0}>‹ Earlier</button><button onClick={()=>navigate(-Math.max(1,Math.floor(width/2)))} disabled={offset===0}>Later ›</button><button onClick={()=>{setOffset(0);setWidth(60);setPin(null)}}>Fit / latest</button><button onClick={()=>setPin(null)} disabled={!pin}>Unpin</button>{tool==='Text'&&<input aria-label="Chart annotation text" placeholder="Type label, then click chart" maxLength={80} value={note} onChange={e=>setNote(e.target.value)}/>}<small>{tool==='Trend'||tool==='Highlight'?(pending?'Choose second point':'Choose first point'):tool==='Text'?'Place text on chart':indicator!=='Off'&&avg.length===0?'Need 5 executed bars':pin?`${selectedTape.length} prints in selection`:'No trade = no candle'}</small></div>
    <small className="sd-chart-note">Actual matched simulation OHLCV · gold reference · drawings local to this open chart. Click a bar for market prints and your executions.</small>
  </section>
}

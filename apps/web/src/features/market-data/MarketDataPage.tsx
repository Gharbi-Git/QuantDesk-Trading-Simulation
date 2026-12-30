import InstrumentExplorer from './InstrumentExplorer'
import type { ExplorerCapabilities } from './InstrumentExplorer'
import VerifiedBarsChart from './VerifiedBarsChart'
import { prepareMarketDataset } from './marketSdk'
import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { acquireOne, datasetBase, datasetPath, marketRequest, query } from './marketApi'
import type { Bar, Dataset, Day, Diagnostics, Inventory, Listing, Project, Replay, ScheduleList } from './marketApi'
import './marketData.css'

const iso = (d: Date) => d.toISOString().slice(0,10)
function dates() {
  const today = new Date(); today.setUTCDate(today.getUTCDate()-1)
  const start = new Date(today); start.setUTCDate(start.getUTCDate()-29)
  return {from:iso(start),to:iso(today)}
}
const fmt=(n:number)=>n.toLocaleString(undefined,{maximumFractionDigits:8})
const stamp=(s:string)=>s.replace('T',' ').replace(/\+00:00$|Z$/,' UTC')
type Tab='Discover'|'Coverage'|'Datasets'|'Ingestion'
export default function MarketDataPage({ownerId}:{ownerId?:string|null}) {
  const [tab,setTab]=useState<Tab>('Discover')
  const [explorer,setExplorer]=useState<ExplorerCapabilities|null>(null)
  useEffect(()=>{
    const controller=new AbortController()
    setExplorer(null)
    void marketRequest<ExplorerCapabilities>('/api/market/explorer/capabilities','GET',undefined,controller.signal)
      .then(c=>{if(!controller.signal.aborted)setExplorer(c)}).catch(()=>{})
    return()=>controller.abort()
  },[ownerId])

  const [instrument,setInstrument]=useState({venue:'XETR',isin:'DE0007164600',...dates()})
  const [search,setSearch]=useState('SAP'); const [kind,setKind]=useState('')
  const [listings,setListings]=useState<Listing[]>([]); const [searchOffset,setSearchOffset]=useState(0)
  const [hasMore,setHasMore]=useState(false)
  const [days,setDays]=useState<Day[]>([]); const [dayScope,setDayScope]=useState('')
  const [inventory,setInventory]=useState<Inventory[]>([])
  const [datasets,setDatasets]=useState<Dataset[]>([]); const [selected,setSelected]=useState<Dataset|null>(null)
  const [replay,setReplay]=useState<Replay|null>(null); const [position,setPosition]=useState(0)
  const [bars,setBars]=useState<Bar[]>([]); const [interval,setIntervalValue]=useState('900')
  const [playing,setPlaying]=useState(false); const [speed,setSpeed]=useState('100')
  const [schedules,setSchedules]=useState<ScheduleList>({items:[],canSchedule:false})
  const [diag,setDiag]=useState<Diagnostics|null>(null)
  const [projects,setProjects]=useState<Project[]>([]); const [project,setProject]=useState('')
  const [alias,setAlias]=useState('market_trades')
  const [allowPartial,setAllowPartial]=useState(false); const [allowMissing,setAllowMissing]=useState(false)
  const [today,setToday]=useState(false)
  const [busy,setBusy]=useState(false); const [error,setError]=useState(''); const [message,setMessage]=useState('')
  const active=useRef(true); const locked=useRef(false)
  useEffect(()=>{active.current=true;return()=>{active.current=false}},[])
  const scope=`${instrument.venue}:${instrument.isin}:${instrument.from}:${instrument.to}`
  const params=()=>query(instrument)
  async function run(task:()=>Promise<void>) {
    if(locked.current) return
    locked.current=true;setBusy(true);setError('');setMessage('');setPlaying(false)
    try {await task()} catch(e) {if(active.current)setError(e instanceof Error?e.message:'Request failed')}
    finally {locked.current=false;if(active.current)setBusy(false)}
  }
  async function discover(offset=0,options=false) {
    const path=options?'/api/market/catalog/options?'+query({underlyingIsin:instrument.isin,offset,limit:50}):
      '/api/market/catalog/instruments?'+query({q:search,venue:instrument.venue,...(kind?{kind}:{}),offset,limit:50})
    const data=await marketRequest<{items:Listing[];hasMore:boolean}>(path)
    setListings(data.items);setHasMore(data.hasMore);setSearchOffset(offset)
    setSearchMode(options);setTab('Discover')
  }
  const [searchMode,setSearchMode]=useState(false)
  async function coverage() {
    const result=await marketRequest<{days:Day[]}>('/api/market/catalog/coverage?'+params())
    setDays(result.days);setDayScope(scope)
  }
  async function listDatasets() {const data=await marketRequest<{items:Dataset[]}>(datasetBase+'?limit=100');setDatasets(data.items)}
  async function selectDataset(d:Dataset) {setSelected(d);setReplay(null);setBars([]);setPosition(0);setPlaying(false)}
  async function loadPage(d:Dataset,offset:number) {
    const data=await marketRequest<Replay>(datasetPath(d)+'/replay?'+query({offset,limit:100}))
    setReplay(data);setPosition(0)
  }
  async function loadSchedules() {
    setSchedules(await marketRequest<ScheduleList>(datasetBase+'/schedules'))
    setDiag(await marketRequest<Diagnostics>(datasetBase+'/diagnostics'))
  }
  function update(key:keyof typeof instrument,value:string) {
    setInstrument(prev=>({...prev,[key]:value}));setDays([]);setDayScope('');setInventory([])
  }
  useEffect(()=>{
    if(!playing||!replay||position>=replay.events.length-1){if(playing)setPlaying(false);return}
    const remaining=replay.events[position+1].elapsedTicks-replay.events[position].elapsedTicks
    // Visual replay preserves ordering. Accelerate idle periods; no simulated quotes or fills.
    const delay=Math.max(20,Math.min(2000,remaining/10_000/Number(speed)))
    const timer=window.setTimeout(()=>setPosition(p=>p+1),delay)
    return()=>window.clearTimeout(timer)
  },[playing,replay,position,speed])
  const current=replay?.events[position]
  function navigate(next:Tab) {
    setTab(next);setError('');setMessage('');setPlaying(false)
    if(next==='Datasets')void run(listDatasets)
    if(next==='Ingestion')void run(loadSchedules)
    if(next==='Coverage')void run(coverage)
  }
  function submitSearch(e:FormEvent){e.preventDefault();void run(()=>discover())}
  return <section className="md-workspace" aria-label="Market Data" data-owner-scope={ownerId?'player':'unknown'}>
    <header className="md-heading"><div><h2>Market Data</h2><p>European equities and derivatives · delayed and historical executed trades</p></div><span className="md-state">Research data</span></header>
    <nav className="md-tabs" aria-label="Market data sections">{(['Discover','Coverage','Datasets','Ingestion'] as const).map(t=><button key={t} type="button" aria-current={tab===t?'page':undefined} disabled={busy} onClick={()=>navigate(t)}>{t}</button>)}</nav>
    <fieldset disabled={busy} className="md-fieldset">
      <div className="md-scope">
        <label>Venue<select value={instrument.venue} onChange={e=>update('venue',e.target.value)}><option>XETR</option><option>XEUR</option></select></label>
        <label>ISIN<input value={instrument.isin} maxLength={12} onChange={e=>update('isin',e.target.value.toUpperCase())}/></label>
        <label>From (UTC)<input type="date" value={instrument.from} onChange={e=>update('from',e.target.value)}/></label>
        <label>To (UTC)<input type="date" value={instrument.to} onChange={e=>update('to',e.target.value)}/></label>
      </div>
      {busy&&<p role="status">Working…</p>}{error&&<p className="md-error" role="alert">{error}</p>}{message&&<p className="md-message" role="status">{message}</p>}
      {tab==='Discover'&&explorer&&<InstrumentExplorer capabilities={explorer} onSelect={(row,next)=>{
        setInstrument(prev=>({...prev,venue:row.venue,isin:row.isin}))
        resetCoverage();setInventory([]);setSelected(null);setReplay(null);setBars([]);setTab(next)
      }}/>}
      {tab==='Discover'&&!explorer&&<div className="md-panel">
        <form className="md-actions" onSubmit={submitSearch}>
          <label>Search instruments<input placeholder="Name, symbol or ISIN" value={search} onChange={e=>setSearch(e.target.value)}/></label>
          <label>Asset type<select value={kind} onChange={e=>setKind(e.target.value)}><option value="">All types</option><option>Equity</option><option>ETF</option><option>ETN</option><option>ETC</option><option>Option</option><option>Future</option></select></label>
          <button type="submit" className="md-primary">Search</button>
          <button type="button" onClick={()=>void run(()=>discover(0,true))}>Options for selected ISIN</button>
        </form>
        <div className="md-table-wrap"><table><thead><tr><th>Instrument</th><th>ISIN</th><th>Type</th><th>Currency</th><th>Expiry / strike</th><th/></tr></thead><tbody>
          {listings.map(x=><tr key={x.venue+':'+x.listingId+':'+x.isin}><td><strong>{x.symbol??x.name}</strong><small>{x.name} · {x.venue}</small></td><td>{x.isin}</td><td>{x.kind}</td><td>{x.currency}</td><td>{x.expiry? `${x.expiry} / ${x.strike??'–'} ${x.optionRight??''}`:'—'}</td><td><button type="button" onClick={()=>{setInstrument(prev=>({...prev,venue:x.venue,isin:x.isin}));resetCoverage();setTab('Coverage')}}>Select</button></td></tr>)}
        </tbody></table>{listings.length===0&&<p>No instruments loaded. Search the imported catalog.</p>}</div>
        <div className="md-actions"><button disabled={searchOffset===0||busy} onClick={()=>void run(()=>discover(Math.max(0,searchOffset-50),searchMode))}>Previous</button><button disabled={!hasMore||busy} onClick={()=>void run(()=>discover(searchOffset+50,searchMode))}>Next</button><span>{listings.length} results in page</span></div>
      </div>}
      {tab==='Coverage'&&<div className="md-panel">
        <div className="md-actions"><button className="md-primary" onClick={()=>void run(coverage)}>Read coverage</button>
          <button onClick={()=>void run(async()=>{const r=await acquireOne(instrument.venue,instrument.isin,instrument.to);await coverage();setMessage(`${r.status}: ${r.provider} / ${r.coverage} · SHA-256 verified`)})}>Acquire end date</button>
          <button onClick={()=>void run(async()=>{await marketRequest('/api/market/trades/backfill?'+params(),'POST');await coverage();setMessage('Backfill completed; review each day below.')})}>Backfill range</button>
          <button onClick={()=>void run(async()=>{const r=await marketRequest<{items:Inventory[]}>('/api/market/catalog/inventory?'+query({venue:instrument.venue,from:instrument.from,to:instrument.to,limit:100}));setInventory(r.items)})}>Venue inventory</button>
        </div>
        <div className="md-kpis"><div><span>Indexed days</span><strong>{days.filter(d=>d.state?.startsWith('Indexed')).length}</strong></div><div><span>Snapshot days</span><strong>{days.filter(d=>d.state==='IndexedSnapshot').length}</strong></div><div><span>Trades indexed</span><strong>{fmt(days.reduce((s,d)=>s+(d.tradeCount??0),0))}</strong></div></div>
        <div className="md-table-wrap"><table><thead><tr><th>Date</th><th>Calendar</th><th>Coverage</th><th>Provider</th><th>Trades</th><th>Action</th></tr></thead><tbody>{dayScope===scope&&days.map(d=><tr key={d.date}><td>{d.date}</td><td>{d.calendarStatus??'Unknown'}</td><td><span className={d.state==='IndexedSnapshot'?'md-good':'md-warn'}>{d.state}</span></td><td>{d.provider??'—'}</td><td>{d.tradeCount===null?'—':fmt(d.tradeCount)}</td><td>{d.recommendedAction}</td></tr>)}</tbody></table></div>
        {inventory.length>0&&<><h3>Venue inventory</h3><div className="md-table-wrap"><table><thead><tr><th>Venue</th><th>ISIN</th><th>Indexed days</th><th>Snapshots</th><th>Trades</th></tr></thead><tbody>{inventory.map(i=><tr key={i.venue+i.isin}><td>{i.venue}</td><td>{i.isin}</td><td>{i.indexedDays}</td><td>{i.snapshotDays}</td><td>{fmt(i.indexedTradeCount)}</td></tr>)}</tbody></table></div></>}
      </div>}
      {tab==='Datasets'&&<div className="md-panel">
        <div className="md-actions"><label className="md-check"><input type="checkbox" checked={allowPartial} onChange={e=>setAllowPartial(e.target.checked)}/>Allow partial days</label><label className="md-check"><input type="checkbox" checked={allowMissing} onChange={e=>setAllowMissing(e.target.checked)}/>Allow missing open/unknown days</label>
          <button className="md-primary" onClick={()=>void run(async()=>{const d=await marketRequest<Dataset>(datasetBase,'POST',{...instrument,allowPartial,allowMissing});await listDatasets();await selectDataset(d);setMessage('Immutable dataset saved.')})}>Build dataset from archives</button>
          <button onClick={()=>void run(async()=>{const d=await prepareMarketDataset({...instrument,allowPartial,allowMissing,acquireMissing:true});await listDatasets();await selectDataset(d);setMessage('Missing eligible dates acquired and immutable dataset verified.')})}>Acquire missing and build</button>
          <button onClick={()=>void run(listDatasets)}>Refresh datasets</button>
        </div>
        <div className="md-table-wrap"><table><thead><tr><th>Instrument</th><th>Range</th><th>Trades</th><th>Completeness</th><th>Version</th><th/></tr></thead><tbody>{datasets.map(d=><tr key={d.datasetId+d.datasetVersion}><td>{d.manifest.venue} {d.manifest.isin}</td><td>{d.manifest.from} – {d.manifest.to}</td><td>{fmt(d.manifest.tradeCount)}</td><td>{d.manifest.completeness}</td><td><code title={d.datasetVersion}>{d.datasetVersion.slice(0,12)}</code></td><td><button onClick={()=>void selectDataset(d)}>Select</button></td></tr>)}</tbody></table>{datasets.length===0&&<p>No saved datasets.</p>}</div>
        {selected&&<section className="md-detail">
          <h3>{selected.manifest.venue} · {selected.manifest.isin}</h3><p>{fmt(selected.manifest.tradeCount)} executable trades · {selected.manifest.completeness}</p>
          <div className="md-actions"><a href={datasetPath(selected)+'/csv'} download>Download CSV</a><a href={datasetPath(selected)+'/bundle'} download>Download verified bundle</a><button onClick={()=>void run(()=>loadPage(selected,0))}>Start replay</button></div>
          <details><summary>Dataset provenance</summary><p>Version: <code className="md-hash">{selected.datasetVersion}</code></p><ul>{selected.manifest.days.map(d=><li key={d.date}>{d.date}: {d.state}, {d.provider??'no provider'}, {d.tradeCount} trades</li>)}</ul></details>
          {replay&&<div className="md-replay"><div className="md-actions"><button disabled={!current||position===0||busy} onClick={()=>{setPlaying(false);setPosition(p=>Math.max(0,p-1))}}>Step back</button><button disabled={!current||position>=replay.events.length-1||busy} onClick={()=>{setPlaying(false);setPosition(p=>p+1)}}>Step forward</button><button disabled={!current||position>=replay.events.length-1||busy} onClick={()=>setPlaying(!playing)}>{playing?'Pause':'Play page'}</button><label>Speed<select value={speed} onChange={e=>setSpeed(e.target.value)}><option>1</option><option>10</option><option>100</option><option>1000</option></select></label><button disabled={!replay.hasMore||busy} onClick={()=>void run(()=>loadPage(selected,replay.nextOffset))}>Next event page</button></div>
            {current&&<><div className="md-kpis"><div><span>Trade price</span><strong>{fmt(current.trade.price)} {current.trade.currency}</strong></div><div><span>Quantity</span><strong>{fmt(current.trade.quantity)}</strong></div><div><span>Sequence</span><strong>{current.sequence+1}/{replay.totalTrades}</strong></div></div><p>{stamp(current.trade.eventTimeUtc)} · {current.trade.executionVenue} · {current.trade.provider}</p><input aria-label="Replay position in page" type="range" min={0} max={Math.max(0,replay.events.length-1)} value={position} onChange={e=>{setPlaying(false);setPosition(Number(e.target.value))}}/><p className="muted">Idle gaps are compressed for visualization; event ordering and timestamps are preserved.</p></>}
          </div>}
          <div className="md-actions"><label>Bar interval<select value={interval} onChange={e=>setIntervalValue(e.target.value)}><option value="60">1 minute</option><option value="300">5 minutes</option><option value="900">15 minutes</option><option value="3600">1 hour</option><option value="86400">1 day</option></select></label><button onClick={()=>void run(async()=>setBars(await marketRequest<Bar[]>(datasetPath(selected)+'/bars?'+query({seconds:interval,limit:1000}))))}>Calculate OHLCV</button></div>
          {bars.length>0&&<VerifiedBarsChart bars={bars}/>}
          {bars.length>0&&<div className="md-table-wrap"><table><thead><tr><th>UTC start</th><th>Currency</th><th>Open</th><th>High</th><th>Low</th><th>Close</th><th>Volume</th></tr></thead><tbody>{bars.map(b=><tr key={b.startUtc+b.currency}><td>{stamp(b.startUtc)}</td><td>{b.currency}</td><td>{fmt(b.open)}</td><td>{fmt(b.high)}</td><td>{fmt(b.low)}</td><td>{fmt(b.close)}</td><td>{fmt(b.volume)}</td></tr>)}</tbody></table></div>}
          <h3>Attach to Research Studio</h3><div className="md-actions"><button onClick={()=>void run(async()=>{const r=await marketRequest<{items:Project[]}>('/api/research/projects?limit=100');setProjects(r.items);setProject(r.items[0]?.id??'')})}>Load my projects</button><label>Project<select value={project} onChange={e=>setProject(e.target.value)}><option value="">Select project</option>{projects.map(p=><option key={p.id} value={p.id}>{p.name}</option>)}</select></label><label>Alias<input value={alias} maxLength={64} onChange={e=>setAlias(e.target.value)}/></label><button disabled={!project||busy} onClick={()=>void run(async()=>{await marketRequest('/api/research/projects/'+encodeURIComponent(project)+'/dataset-attachments','POST',{datasetId:selected.datasetId,datasetVersion:selected.datasetVersion,alias,format:'csv'});setMessage('Exact dataset version attached to the project.')})}>Attach CSV version</button></div>
          <p className="muted">Attachments are immutable references. Select authorized CSV versions in Research Studio before running with the opt-in native dataset policy.</p>
        </section>}
      </div>}
      {tab==='Ingestion'&&<div className="md-panel">
        <div className="md-actions"><button onClick={()=>void run(loadSchedules)}>Refresh status</button><label className="md-check"><input type="checkbox" checked={today} onChange={e=>setToday(e.target.checked)}/>Include current UTC day</label><button className="md-primary" disabled={!schedules.canSchedule||busy} onClick={()=>void run(async()=>{await marketRequest(datasetBase+'/schedules','POST',{venue:instrument.venue,isin:instrument.isin,includeToday:today});await loadSchedules()})}>Schedule instrument</button></div>
        <p>{schedules.canSchedule?'Scheduled polling enabled for your operator account.':'Ingestion is disabled or your account is not an authorized operator.'} Sources remain delayed/snapshot based.</p>
        <div className="md-table-wrap"><table><thead><tr><th>Venue / ISIN</th><th>Current day</th><th>Next due (UTC)</th><th>Last outcome</th><th/></tr></thead><tbody>{schedules.items.map(s=><tr key={s.id}><td>{s.venue} {s.isin}</td><td>{s.includeToday?'Yes':'No'}</td><td>{stamp(s.nextDueUtc)}</td><td>{s.lastStatus??'Pending'} {s.lastReason??''}</td><td><button onClick={()=>void run(async()=>{await marketRequest(datasetBase+'/schedules/'+encodeURIComponent(s.id),'DELETE');await loadSchedules()})}>Remove</button></td></tr>)}</tbody></table></div>
        {diag&&<div className="md-kpis"><div><span>Dataset operations · process</span><strong>{diag.metrics.completed}</strong></div><div><span>Rejected operations</span><strong>{diag.metrics.rejected}</strong></div><div><span>Ingestion runs / unsuccessful</span><strong>{diag.metrics.ingestionRuns} / {diag.metrics.ingestionFailures}</strong></div></div>}
      </div>}
    </fieldset>
  </section>
  function resetCoverage(){setDays([]);setDayScope('');setInventory([])}
}

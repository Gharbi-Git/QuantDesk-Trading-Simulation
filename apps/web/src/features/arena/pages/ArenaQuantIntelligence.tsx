import {FinancialHelp} from '../../education/FinancialHelp'
import type {LessonId} from '../../education/catalog'
import { useEffect, useMemo, useState } from 'react'
import type { ArenaMarket } from '../api/tradingView'
import type { Activity } from '../api/workstation'
import { appendBookSample, executionQuality, liquidity, rollingStatistics, rollingTradeVwap, simulateDepth, statistics } from '../api/quantIntelligence'
import type { BookSample, Observation, Side } from '../api/quantIntelligence'
import './arena-quant.css'

type Props = { market: ArenaMarket; points: Observation[]; activity: Activity|null; marketStale: boolean; activityStale: boolean; receivedAt: number }
const fmt=(n:number|null|undefined,d=3)=>n==null||!Number.isFinite(n)?'—':n.toFixed(d)
const pct=(n:number|null|undefined,d=3)=>n==null||!Number.isFinite(n)?'—':`${(100*n).toFixed(d)}%`
const usd=(n:number|null|undefined,d=4)=>n==null||!Number.isFinite(n)?'—':`$${n.toFixed(d)}`
const utc=(s:string|number|null)=>s===null?'—':new Date(s).toISOString().slice(11,23)+' UTC'
function Metric({label,value,help,topic}:{label:string;value:string;help:string;topic:LessonId}){
  return <div className="arena-quant-metric"><small>{label} <FinancialHelp topic={topic}/></small><strong>{value}</strong><small>{help}</small></div>
}
type PlotPoint={time:number;value:number|null}
// Plot observed values only; no fabricated warmup values or connecting missing samples.
function SeriesPlot({title,points,unit,topic,maxGap=Infinity}:{title:string;points:PlotPoint[];unit:string;topic:LessonId;maxGap?:number}){
  const valid=points.filter((p):p is {time:number;value:number}=>p.value!==null&&Number.isFinite(p.value)&&Number.isFinite(p.time))
  if(!valid.length)return <div className="arena-quant-plot"><h4>{title} <FinancialHelp topic={topic}/></h4><small>Collecting observations…</small></div>
  const rawLo=Math.min(...valid.map(p=>p.value)),rawHi=Math.max(...valid.map(p=>p.value)),pad=Math.max((rawHi-rawLo)*.08,Math.abs(rawHi)*.00001,.000001)
  const lo=rawLo-pad,hi=rawHi+pad,first=valid[0].time,last=valid.at(-1)!.time
  const x=(t:number)=>52+(t-first)/Math.max(1,last-first)*450,y=(v:number)=>130-(v-lo)/(hi-lo)*108
  let path='',previous:PlotPoint|null=null
  for(const p of points){if(p.value===null||!Number.isFinite(p.value)){previous=null;continue}path+=`${previous&&p.time-previous.time<=maxGap?'L':'M'}${x(p.time)},${y(p.value)} `;previous=p}
  return <div className="arena-quant-plot"><h4>{title} <FinancialHelp topic={topic}/></h4><svg role="img" aria-label={`${title}, ${valid.length} observations, ${unit}`} viewBox="0 0 520 159">
    {[0,1,2,3].map(i=>{const v=lo+i*(hi-lo)/3;return <g key={i}><line x1="52" x2="502" y1={y(v)} y2={y(v)} stroke="currentColor" opacity=".14"/><text x="47" y={y(v)+3} textAnchor="end" fill="currentColor" fontSize="9">{v.toPrecision(3)}</text></g>})}
    <path d={path} fill="none" stroke="#8fbadf" strokeWidth="1.5" vectorEffect="non-scaling-stroke"/>{valid.map(p=><circle key={p.time} cx={x(p.time)} cy={y(p.value)} r="1.8" fill="#8fbadf"><title>{utc(p.time)} · {fmt(p.value,6)} {unit}</title></circle>)}
    <text x="52" y="149" fontSize="9" fill="currentColor">{utc(first)}</text><text x="502" y="149" fontSize="9" fill="currentColor" textAnchor="end">{utc(last)}</text>
  </svg><small>{valid.length} observations · {unit}</small></div>
}
function Histogram({bins}:{bins:ReturnType<typeof statistics>['histogram']}){
  if(!bins.length)return <div className="arena-quant-plot"><h4>Log-return distribution <FinancialHelp topic="histogram"/></h4><small>Need at least two consecutive reference observations.</small></div>
  const max=Math.max(...bins.map(b=>b.count)),w=450/bins.length
  return <div className="arena-quant-plot"><h4>Log-return distribution <FinancialHelp topic="histogram"/></h4><svg role="img" aria-label="Histogram of observed logarithmic returns" viewBox="0 0 520 166">
    {[0,1,2].map(i=>{const count=Math.round(max*i/2),y=130-count/max*105;return <g key={i}><line x1="52" x2="502" y1={y} y2={y} opacity=".15" stroke="currentColor"/><text x="46" y={y+3} fontSize="9" textAnchor="end" fill="currentColor">{count}</text></g>})}
    {bins.map((b,i)=><rect key={i} x={52+i*w+1} y={130-b.count/max*105} width={Math.max(1,w-2)} height={b.count/max*105} fill="#bda47a"><title>{pct(b.lo,5)} to {pct(b.hi,5)} · {b.count} returns</title></rect>)}
    <text x="52" y="147" fontSize="10" fill="currentColor">{pct(bins[0].lo,4)}</text><text x="502" y="147" fontSize="10" fill="currentColor" textAnchor="end">{pct(bins.at(-1)!.hi,4)}</text>
  </svg><small>Observed returns, not a fitted probability model.</small></div>
}
export function ArenaQuantIntelligence({market,points,activity,marketStale,activityStale,receivedAt}:Props){
  const [open,setOpen]=useState(false),[tab,setTab]=useState<'statistics'|'liquidity'|'execution'>('statistics')
  const [windowSize,setWindowSize]=useState(20),[side,setSide]=useState<Side>('Buy'),[quantity,setQuantity]=useState('10'),[limit,setLimit]=useState('')
  const [samples,setSamples]=useState<BookSample[]>([])
  useEffect(()=>{if(!marketStale&&market.book)setSamples(old=>appendBookSample(old,market.book!,receivedAt))},[market.book,marketStale,receivedAt])
  const stat=useMemo(()=>statistics(points,windowSize),[points,windowSize])
  const rolling=useMemo(()=>rollingStatistics(points,windowSize),[points,windowSize])
  const book=marketStale?null:market.book
  const depth=book?liquidity(book):null
  const simulation=book?simulateDepth(book,side,Number(quantity),limit.trim()===''?null:Number(limit)):null
  const vwap=!marketStale&&!activityStale&&activity&&stat.windowReady&&stat.fromUtc&&stat.toUtc?rollingTradeVwap(activity.prints,stat.fromUtc,stat.toUtc):null
  const quality=!activityStale&&activity?executionQuality(activity):null
  const latest=points.at(-1),current=latest?.step===market.step&&latest.price===market.referencePrice&&Date.parse(latest.atUtc)===Date.parse(market.plannedAtUtc)
  const statsAvailable=!marketStale&&current
  return <section className="arena-quant" aria-label="Quantitative intelligence">
    <div className="arena-quant-header"><div><span className="arena-mode-label">QUANTITATIVE RESEARCH</span><h4>Market Intelligence &amp; Execution Analytics</h4><small>{market.instrumentId} · Read-only analytics · No orders submitted here</small></div><button type="button" className="button button-secondary" aria-expanded={open} onClick={()=>setOpen(v=>!v)}>{open?'Close quant workspace':'Open quant workspace'}</button></div>
    {open&&<><div className="arena-pro-toolbar arena-quant-tabs" role="group" aria-label="Quantitative workspace tabs">
      {(['statistics','liquidity','execution'] as const).map(t=><button key={t} type="button" aria-pressed={tab===t} onClick={()=>setTab(t)}>{t==='statistics'?'Market statistics':t==='liquidity'?'Liquidity & depth':'Execution quality'}</button>)}
    </div>
    {marketStale&&<p className="arena-quant-warning" role="status">Market snapshot unavailable or stale. Current market analytics and depth estimates are paused.</p>}
    {tab==='statistics'&&<><div className="arena-quant-controls"><label>Window (market steps) <select value={windowSize} onChange={e=>setWindowSize(Number(e.target.value))}>{[10,20,50,100].map(n=><option key={n} value={n}>{n}</option>)}</select></label><small>{stat.observations} consecutive reference observations · {stat.returns.length}/{windowSize} returns · {stat.windowReady?'Full return window':'Warming up'}</small></div>
      {statsAvailable?<><div className="arena-quant-metrics">
        <Metric topic="logReturn" label="Latest log return" value={pct(stat.latestReturn,5)} help="ln(Sₜ/Sₜ₋₁) per step"/>
        <Metric topic="volatility" label="Rolling volatility" value={pct(stat.volatility,5)} help="Sample σ per step, not annualized"/>
        <Metric topic="zScore" label="Price Z-score" value={fmt(stat.zScore)} help="(latest − mean) / sample σ"/>
        <Metric topic="rateChange" label="Rate of change" value={pct(stat.rateOfChange)} help="Sₜ/Sₜ₋ₙ − 1"/>
        <Metric topic="variance" label="Realized variance" value={stat.realizedVariance===null?'—':stat.realizedVariance.toExponential(5)} help="Σ log return² over window"/>
        <Metric topic="skew" label="Skewness" value={fmt(stat.skewness)} help="m₃ / m₂^(3/2), ≥20 returns"/>
        <Metric topic="kurtosis" label="Excess kurtosis" value={fmt(stat.excessKurtosis)} help="m₄ / m₂² − 3, ≥20 returns"/>
        <Metric topic="autocorrelation" label="Lag-1 autocorrelation" value={fmt(stat.autocorrelation)} help="Pearson correlation of adjacent returns"/>
        <Metric topic="vwap" label="Settled trade VWAP" value={usd(vwap?.vwap)} help={vwap?`${vwap.quantity} shares · checkpoint ${activity!.checkpoint} · window (${utc(stat.fromUtc)}, ${utc(stat.toUtc)}]`:'Requires full window and settled prints'}/>
        <Metric topic="referenceVwap" label="Reference vs trade VWAP" value={pct(vwap?market.referencePrice/vwap.vwap-1:null)} help="Reference / VWAP − 1; not a fill price"/>
      </div><div className="arena-quant-plots"><Histogram bins={stat.histogram}/><SeriesPlot topic="logReturn" title="Log returns" unit="% per step" points={stat.returnSeries.map(p=>({time:Date.parse(p.atUtc),value:100*p.value}))}/><SeriesPlot topic="volatility" title="Rolling volatility" unit="% per step" points={rolling.map(p=>({time:Date.parse(p.atUtc),value:p.volatility===null?null:100*p.volatility}))}/><SeriesPlot topic="zScore" title="Rolling price Z-score" unit="σ" points={rolling.map(p=>({time:Date.parse(p.atUtc),value:p.zScore}))}/></div></>:<small>Waiting for a matching current reference history.</small>}
      <small>Reference-market cycle prices, not transaction prices. Missing steps restart the statistical window; flat windows have undefined Z-score and standardized moments. Moments are descriptive, not bias-corrected estimators. Short samples cannot establish a trading signal.</small>{activityStale&&<small role="status">Settled activity is unavailable or stale; VWAP is withheld.</small>}</>}
    {tab==='liquidity'&&<>{depth?<><div className="arena-quant-metrics">
      <Metric topic="orderBook" label="Best bid" value={usd(depth.bestBid)} help={`${depth.bidDepth} total displayed bid shares`}/><Metric topic="orderBook" label="Best ask" value={usd(depth.bestAsk)} help={`${depth.askDepth} total displayed ask shares`}/>
      <Metric topic="midpoint" label="Midpoint" value={usd(depth.mid)} help="(best bid + best ask) / 2"/><Metric topic="microprice" label="Microprice" value={usd(depth.microprice)} help="(ask × bid qty + bid × ask qty) / total best qty"/>
      <Metric topic="spread" label="Quoted spread" value={fmt(depth.spreadBps,2)==='—'?'—':`${fmt(depth.spreadBps,2)} bps`} help={`Ask − bid: ${usd(depth.spread)}`}/><Metric topic="imbalance" label="Displayed depth imbalance" value={pct(depth.imbalance,2)} help="(bid qty − ask qty) / total qty"/>
    </div><small>Native journal watermark {book!.sequence} · browser receipt {utc(receivedAt)} · top 10 levels per side.</small></>:<small>Awaiting valid uncrossed book depth.</small>}
      <div className="arena-quant-plots"><SeriesPlot topic="spread" title="Sampled quoted spread" unit="bps" maxGap={10000} points={samples.map(p=>({time:p.receivedAt,value:p.spreadBps}))}/><SeriesPlot topic="imbalance" title="Sampled depth imbalance" unit="%" maxGap={10000} points={samples.map(p=>({time:p.receivedAt,value:p.imbalance===null?null:100*p.imbalance}))}/></div><small>Browser-local samples (up to 120 successful polls); not complete exchange quote history. Refreshing clears this history. One-sided books have no midpoint or spread.</small>
      <div className="arena-quant-simulator"><h4>Pre-trade displayed-depth simulator</h4><div className="arena-quant-controls"><label>Side <select value={side} onChange={e=>setSide(e.target.value as Side)}><option>Buy</option><option>Sell</option></select></label><label>Shares <input type="number" min="1" max="100000" step="1" value={quantity} onChange={e=>setQuantity(e.target.value)}/></label><label>Optional price cap / floor <input type="number" min="0.0001" step="0.0001" placeholder="No limit (estimate only)" value={limit} onChange={e=>setLimit(e.target.value)}/></label></div>
        {simulation?<><div className="arena-quant-table"><table><thead><tr><th>Price</th><th>Displayed shares</th><th>Estimated fill</th></tr></thead><tbody>{simulation.fills.map(f=><tr key={f.price}><td>{usd(f.price)}</td><td>{f.quantity}</td><td>{f.fill}</td></tr>)}</tbody></table></div><div className="arena-quant-metrics"><Metric topic="estimatedFill" label="Average estimated fill" value={usd(simulation.average)} help="Σ price × filled qty / filled qty"/><Metric topic="estimatedFill" label="Estimated notional" value={usd(simulation.notional,2)} help="Excludes transaction costs"/><Metric topic="previewRatio" label="Fill ratio" value={pct(simulation.fillRatio,2)} help={`${simulation.filled} filled · ${simulation.remaining} unfilled`}/><Metric topic="previewRatio" label="Displayed depth consumed" value={pct(simulation.depthConsumed,2)} help="Filled / displayed opposite-side qty"/><Metric topic="slippage" label="Slippage vs best quote" value={fmt(simulation.slippageBps,2)} help="Adverse price difference in bps"/><Metric topic="slippage" label="Cost vs midpoint" value={fmt(simulation.midpointCostBps,2)} help="One-way estimated cost in bps"/></div>{simulation.remaining>0&&<p className="arena-quant-warning">Displayed depth within your price constraint does not cover {simulation.remaining} requested shares.</p>}</>:<small>Enter a valid whole-share quantity and positive optional limit, and wait for current book depth.</small>}
        <small>Hypothetical book walk only. Displayed liquidity may include your own resting orders; this is not an account-eligible execution quote. Does not check cash, inventory, self-trade protection, queue position or concurrent changes. No market order is created. Use the existing order ticket to trade.</small></div></>}
    {tab==='execution'&&<><h4>Your settled executions</h4>{quality?<><div className="arena-quant-metrics"><Metric topic="orders" label="Accepted orders" value={String(quality.acceptedOrders)} help="Participant-owned accepted orders"/><Metric topic="fillRatio" label="Settled fills" value={String(quality.ownPrints)} help={`${quality.filledShares} executed shares`}/><Metric topic="fillRatio" label="Accepted-order fill ratio" value={pct(quality.fillRatio,2)} help="Settled shares / accepted original shares (including open orders)"/><Metric topic="limitImprovement" label="Limit price improvement" value={usd(quality.limitImprovementUsd,2)} help="Quantity-weighted savings vs own limits"/><Metric topic="limitImprovement" label="Limit improvement (bps)" value={fmt(quality.limitImprovementBps,2)} help="Improvement / filled limit notional"/><Metric topic="fillTime" label="Admission-to-fill" value={fmt(quality.weightedAdmissionToFillMs,1)} help="Quantity-weighted elapsed ms; includes resting time"/><Metric topic="fillTime" label="Mean time to first fill" value={fmt(quality.meanFirstFillMs,1)} help="ms per filled order, not network latency"/></div><small>Settled checkpoint {activity!.checkpoint} · uses your own order IDs only.</small></>:<small role="status">Waiting for a valid participant-scoped settled activity snapshot.</small>}<small>Historical arrival quotes and execution-time midpoints are not persisted in the current API. Actual arrival-price slippage, effective spread and causal market impact are therefore unavailable; limit improvement is a separate benchmark.</small></>}
    </>}
  </section>
}

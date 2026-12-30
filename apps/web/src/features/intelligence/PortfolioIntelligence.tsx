import { useEffect, useState } from 'react'
import type { FormEvent } from 'react'
import './intelligence.css'

type Dataset = { id: string; available: boolean; symbols?: string[]; first?: string; last?: string; kind?: string; reason?: string }
type Allocation = { weights: Record<string,number>; annual_mean: number; annual_volatility: number; sharpe: number|null; effective_holdings?: number; one_way_turnover?: number|null; positions?: {symbol:string; weight:number; virtual_amount:number; risk_share:number|null;weight_change:number|null}[]; solver_certificate_gap?: number }
type Result = {
  version:string; symbols:string[];
  provenance:{dataset:string; kind:string; currency:string; last_observed_close:string; valid_returns:number; window_sessions:number; first_valid_return:string; last_valid_return:string; price_basis_note:string; as_of_sha256:string; excluded_return_dates:string[]; annualization:number};
  objective:Allocation; benchmark:Allocation; current:Allocation|null; hrp:Allocation;
  frontier:{mean:number; volatility:number}[]; correlation:number[][]; pca:{explained_variance_ratio:number[]};
  forecast:{status:string;reason?:string;model?:string;origin?:string;last_training_target_end?:string;training_origins?:number;training_sha256?:string;
    assets?:{symbol:string;forecast:number;persistence21:number;persistence63:number}[];
    explanation?:{symbol:string;base:number;prediction:number;contributions:Record<string,number>;residual:number;background_rows:number};
    hybrid?:{weights:Record<string,number>;estimated_volatility:number};warnings?:string[]};
  warnings:string[];
}
const pct=(x:number|null|undefined)=>x==null?'—':`${(100*x).toFixed(2)}%`
const num=(x:number|null|undefined)=>x==null?'—':x.toFixed(3)
const dollars=(x:number)=>new Intl.NumberFormat('en-US',{style:'currency',currency:'USD',maximumFractionDigits:2}).format(x)
const colors=['#e6bc6d','#70bfb5','#7f9ee4','#c396df','#c6d98b','#e69b85','#94b9df','#b3a9a1']
const profiles=[['conservative','Minimum risk','Minimize historical variance'],['balanced','Balanced','Trade historical mean against risk'],['growth','Risk budget','Maximize mean under a volatility ceiling'],['risk_adjusted','Risk adjusted','Maximize positive-excess Sharpe'],['target','Return floor','Minimize risk for a historical mean target']]
async function getJson(url:string, init?:RequestInit) {
  const r=await fetch(url,{...init,credentials:'same-origin',cache:'no-store'})
  if(!r.headers.get('content-type')?.includes('application/json')) throw new Error(`Unexpected server response (${r.status}). Sign in or check the API.`)
  const data=await r.json()
  if(!r.ok) throw new Error(typeof data.detail==='string'?data.detail:`Request rejected (${r.status}). Check your inputs.`)
  return data
}
function Frontier({result}:{result:Result}) {
  const all=[...result.frontier,...[result.objective,result.benchmark,result.current,result.hrp].filter((a):a is Allocation=>a!==null).map(a=>({mean:a.annual_mean,volatility:a.annual_volatility}))]
  const xmin=Math.min(...all.map(a=>a.volatility)), xmax=Math.max(...all.map(a=>a.volatility))
  const ymin=Math.min(...all.map(a=>a.mean)), ymax=Math.max(...all.map(a=>a.mean))
  const dx=Math.max(xmax-xmin,.001),dy=Math.max(ymax-ymin,.001)
  const x=(v:number)=>60+(v-xmin)/dx*460, y=(v:number)=>220-(v-ymin)/dy*175
  return <svg className="pi-frontier" viewBox="0 0 570 270" role="img" aria-label="Historical efficient frontier, chosen allocation, and benchmarks">
    {[0,.25,.5,.75,1].map(t=><g key={t}><line x1="60" x2="520" y1={y(ymin+t*dy)} y2={y(ymin+t*dy)} stroke="currentColor" opacity=".12"/><text x="53" y={y(ymin+t*dy)+4} textAnchor="end">{pct(ymin+t*dy)}</text><text x={x(xmin+t*dx)} y="239" textAnchor="middle">{pct(xmin+t*dx)}</text></g>)}
    <path d="M60 35V220H520" stroke="currentColor" fill="none" opacity=".45"/>
    <polyline points={result.frontier.map(a=>`${x(a.volatility)},${y(a.mean)}`).join(' ')} stroke="#e6bc6d" strokeWidth="3" fill="none"/>
    {[['Selected',result.objective,'#e6bc6d'],['Equal',result.benchmark,'#70bfb5'],['HRP',result.hrp,'#7f9ee4'],['Current',result.current,'#c396df']].map(([name,a,c])=>{const v=a as Allocation|null;return v&&<circle key={String(name)} cx={x(v.annual_volatility)} cy={y(v.annual_mean)} r="6" fill={String(c)} stroke="#151c29" strokeWidth="2"><title>{String(name)}: {pct(v.annual_volatility)} risk / {pct(v.annual_mean)} mean</title></circle>})}
    <text x="290" y="260" textAnchor="middle">Annualized volatility</text><text x="60" y="19">Annual arithmetic mean</text>
  </svg>
}
export function PortfolioIntelligence({accountId}:{accountId:string|null}) {
  const [catalog,setCatalog]=useState<Dataset[]>([])
  const [dataset,setDataset]=useState('kaggle')
  const [symbols,setSymbols]=useState<string[]>([])
  const [asOf,setAsOf]=useState('')
  const [lookback,setLookback]=useState('252')
  const [profile,setProfile]=useState('balanced')
  const [cap,setCap]=useState('40')
  const [capital,setCapital]=useState('10000')
  const [rf,setRf]=useState('3')
  const [riskAversion,setRiskAversion]=useState('10')
  const [ceiling,setCeiling]=useState('20')
  const [target,setTarget]=useState('10')
  const [compare,setCompare]=useState(false)
  const [forecast,setForecast]=useState(false)
  const [explain,setExplain]=useState('')
  const [detail,setDetail]=useState('simple')
  const [result,setResult]=useState<Result|null>(null)
  const [busy,setBusy]=useState(false)
  const [error,setError]=useState('')
  const [revision,setRevision]=useState(0)
  const [catalogBusy,setCatalogBusy]=useState(true)
  useEffect(()=>{
    const controller=new AbortController()
    setCatalogBusy(true);setError('')
    getJson('/api/portfolio-intelligence/catalog',{signal:controller.signal}).then(data=>{
      if(controller.signal.aborted)return
      setCatalog(data.datasets)
      const first=(data.datasets as Dataset[]).find(d=>d.available&&d.id==='kaggle')??(data.datasets as Dataset[]).find(d=>d.available)
      setCompare(false);if(first){setDataset(first.id);setSymbols(first.symbols??[]);setAsOf(first.last??'');setExplain(first.symbols?.[0]??'')}
    }).catch(e=>{if(!controller.signal.aborted)setError(String(e.message??e))}).finally(()=>{if(!controller.signal.aborted)setCatalogBusy(false)})
    return()=>controller.abort()
  },[revision])
  const source=catalog.find(d=>d.id===dataset)
  function changeDataset(id:string) {
    const d=catalog.find(x=>x.id===id)
    setDataset(id);setSymbols(d?.symbols??[]);setAsOf(d?.last??'');setExplain(d?.symbols?.[0]??'');setCompare(false);setResult(null)
  }
  async function submit(e:FormEvent) {
    e.preventDefault();setResult(null);setError('');setBusy(true)
    try {
      const token=await getJson('/api/auth/csrf')
      const r=await getJson('/api/portfolio-intelligence/analyze',{method:'POST',headers:{'Content-Type':'application/json','X-CSRF-TOKEN':token.csrfToken},body:JSON.stringify({
        dataset,symbols,asOf:asOf||null,lookback:Number(lookback),profile,cap:Number(cap)/100,capital:Number(capital),rf:Number(rf)/100,
        riskAversion:Number(riskAversion),maxVolatility:Number(ceiling)/100,targetReturn:profile==='target'?Number(target)/100:null,
        forecast,explainSymbol:forecast?(symbols.includes(explain)?explain:symbols[0]):null,accountId:compare?accountId:null
      })})
      setResult(r)
    } catch(e){setError(e instanceof Error?e.message:String(e))}
    finally{setBusy(false)}
  }
  return <div className="pi-workspace">
    <header className="pi-hero"><div><span className="pi-kicker">QUANTDESK / RESEARCH STUDIO</span><h2>Portfolio Intelligence</h2><p>Build, compare and understand a virtual portfolio. Explore the trade-off between risk, diversification and historical return.</p></div><div className="pi-orbit" aria-hidden="true"><span>Σ</span><i/><b/></div><div className="pi-source-pill">Historical research · No live execution</div></header>
    <div className="pi-notice"><strong>Research data only</strong> · Kaggle prices end in 2017. Synthetic prices are artificial. Current-account comparisons use today’s eligible stock weights against historical estimates, not today's market risk.</div>
    {error&&<div className="pi-error" role="alert">{error}</div>}
    <div className="pi-layout">
      <form className="pi-panel pi-controls" onSubmit={submit}>
        <div className="pi-heading"><span className="pi-kicker">01 / CONFIGURE</span><h3>Your portfolio experiment</h3></div>
        <fieldset disabled={busy||catalogBusy}>
          <label>Data source<select value={dataset} onChange={e=>changeDataset(e.target.value)}>{catalog.map(d=><option value={d.id} key={d.id} disabled={!d.available}>{d.id==='kaggle'?'Historical equities / ETFs':'Synthetic demo'}{!d.available?' — unavailable':''}</option>)}</select></label>
          <button className="pi-secondary" type="button" onClick={()=>{setResult(null);setRevision(v=>v+1)}}>Refresh data catalog</button>
          {source?.available&&<small>{source.first} → {source.last} · USD daily closes</small>}
          <label>Analysis date<input type="date" required min={source?.first} max={source?.last} value={asOf} onChange={e=>{setAsOf(e.target.value);setResult(null)}}/></label>
          <label>Estimation window<select value={lookback} onChange={e=>{setLookback(e.target.value);setResult(null)}}><option value="126">126 sessions · ~6 months</option><option value="252">252 sessions · ~1 year</option><option value="756">756 sessions · ~3 years</option><option value="5000">All available history</option></select></label>
          <div className="pi-field-title">Asset universe <small>{symbols.length} selected</small></div>
          <div className="pi-chips">{source?.symbols?.map(s=><button type="button" aria-pressed={symbols.includes(s)} key={s} onClick={()=>{setSymbols(old=>old.includes(s)?old.filter(a=>a!==s):[...old,s]);setResult(null)}}>{s}</button>)}</div>
          <label className="pi-check"><input type="checkbox" checked={compare} disabled={!accountId||dataset!=='kaggle'} onChange={e=>{setCompare(e.target.checked);setResult(null)}}/>Compare my personal stock holdings</label>
          {compare&&<small>Cash and options excluded. All held stocks must be selected and recently marked. Uses invested stock value as the virtual allocation amount.</small>}
          <label>Virtual capital (USD)<input type="number" min="1" max="1000000000" step="1" disabled={compare} value={capital} onChange={e=>{setCapital(e.target.value);setResult(null)}} required/></label>
          <div className="pi-field-title">Objective</div>
          <div className="pi-profiles">{profiles.map(([id,name,desc])=><button key={id} type="button" aria-pressed={profile===id} onClick={()=>{setProfile(id);setResult(null)}}><strong>{name}</strong><small>{desc}</small></button>)}</div>
          <div className="pi-two"><label>Max asset weight (%)<input required type="number" min="1" max="100" step=".1" value={cap} onChange={e=>{setCap(e.target.value);setResult(null)}}/></label><label>Risk-free rate (%)<input required type="number" min="-50" max="50" step=".1" value={rf} onChange={e=>{setRf(e.target.value);setResult(null)}}/></label></div>
          {profile==='balanced'&&<label>Risk aversion λ<input required type="number" min="0" max="1000" step=".1" value={riskAversion} onChange={e=>{setRiskAversion(e.target.value);setResult(null)}}/></label>}
          {profile==='growth'&&<label>Annual volatility ceiling (%)<input required type="number" min=".1" max="200" step=".1" value={ceiling} onChange={e=>{setCeiling(e.target.value);setResult(null)}}/></label>}
          {profile==='target'&&<label>Annual mean floor (%)<input required type="number" min="-100" max="200" step=".1" value={target} onChange={e=>{setTarget(e.target.value);setResult(null)}}/></label>}
          <label className="pi-check"><input type="checkbox" checked={forecast} onChange={e=>{setForecast(e.target.checked);setResult(null)}}/>Include AI risk forecast &amp; explanation</label>
          {forecast&&<label>Explain asset<select value={symbols.includes(explain)?explain:symbols[0]??''} onChange={e=>{setExplain(e.target.value);setResult(null)}}>{symbols.map(s=><option key={s}>{s}</option>)}</select></label>}
        </fieldset>
        {symbols.length*Number(cap)<100&&<small role="status">Weight cap is infeasible for this universe. Increase cap or choose more assets.</small>}
        <button className="pi-primary" type="submit" disabled={busy||catalogBusy||!source?.available||symbols.length<2||symbols.length*Number(cap)<100||(!accountId&&compare)}>{busy?'Computing research models…':'Run portfolio analysis'}</button>
      </form>
      <section className="pi-results" aria-live="polite">
        <div className="pi-results-heading"><div><span className="pi-kicker">02 / EXPLORE</span><h3>Intelligence report</h3></div><div className="pi-segments">{['simple','advanced','quantitative'].map(d=><button type="button" aria-pressed={detail===d} key={d} onClick={()=>setDetail(d)}>{d}</button>)}</div></div>
        {!result&&<div className="pi-panel pi-empty"><span aria-hidden="true">◈</span><h3>{busy?'Building your analysis':'Discover your allocation'}</h3><p>{busy?'The engine is estimating covariance, solving the constrained optimization and, if selected, fitting the risk model.':'Select an objective, assets and a historical date. The report will compare your model portfolio with equal weights and hierarchical risk parity.'}</p></div>}
        {result&&<>
          <div className="pi-kpis">{[['Historical mean',pct(result.objective.annual_mean)],['Estimated volatility',pct(result.objective.annual_volatility)],['Illustrative Sharpe',num(result.objective.sharpe)],['Effective holdings',num(result.objective.effective_holdings)]].map(([k,v])=><div className="pi-panel" key={k}><small>{k}</small><strong>{v}</strong></div>)}</div>
          <div className="pi-panel"><span className="pi-kicker">ALLOCATION / {result.provenance.last_observed_close}</span><h3>Where the virtual capital goes</h3><div className="pi-stack" aria-hidden="true">{Object.entries(result.objective.weights).map(([s,w],i)=><div key={s} style={{width:`${w*100}%`,background:colors[i%colors.length]}}/>)}</div>
            <div className="pi-weights">{result.objective.positions?.map((p,i)=><div key={p.symbol}><span className="pi-dot" style={{background:colors[i%colors.length]}}/><strong>{p.symbol}</strong><div className="pi-weight-track"><i style={{width:`${p.weight*100}%`,background:colors[i%colors.length]}}/></div><span>{pct(p.weight)}</span><span>{dollars(p.virtual_amount)}</span></div>)}</div>
            <p>Fully invested stock/ETF sleeve, with no cash, leverage or trading action.</p>
          </div>
          <div className="pi-panel"><h3>Compare approaches</h3><div className="pi-scroll"><table><thead><tr><th>Approach</th><th>Mean</th><th>Volatility</th><th>Sharpe</th></tr></thead><tbody>{([['Selected objective',result.objective],['Equal weight',result.benchmark],['Capped HRP',result.hrp],['Current stock sleeve',result.current]] as [string,Allocation|null][]).map(([name,a])=>a&&<tr key={name}><th>{name}</th><td>{pct(a.annual_mean)}</td><td>{pct(a.annual_volatility)}</td><td>{num(a.sharpe)}</td></tr>)}</tbody></table></div>{result.current&&<p>Illustrative one-way weight turnover: {pct(result.objective.one_way_turnover)}. Not an executable order list.</p>}</div>
          <div className="pi-panel"><h3>Risk–return landscape</h3><Frontier result={result}/><p>Gold: constrained efficient frontier and selected allocation · teal: equal weight · blue: capped HRP · purple: current holdings.</p></div>
          {detail!=='simple'&&<><div className="pi-panel"><h3>Allocation diagnostics</h3><div className="pi-scroll"><table><thead><tr><th>Asset</th>{result.current&&<th>Current</th>}<th>Target</th>{result.current&&<th>Change (pp)</th>}<th>Risk share</th></tr></thead><tbody>{result.objective.positions?.map(p=><tr key={p.symbol}><th>{p.symbol}</th>{result.current&&<td>{pct(result.current.weights[p.symbol])}</td>}<td>{pct(p.weight)}</td>{result.current&&<td>{p.weight_change==null?'—':`${(100*p.weight_change).toFixed(2)}`}</td>}<td>{pct(p.risk_share)}</td></tr>)}</tbody></table></div><p>Risk shares use historical covariance; negative contributions can offset portfolio variance. Weight changes are illustrative, not orders.</p></div><div className="pi-panel"><h3>Correlation matrix</h3><div className="pi-scroll"><table className="pi-heat"><thead><tr><th></th>{result.symbols.map(s=><th key={s}>{s}</th>)}</tr></thead><tbody>{result.correlation.map((row,i)=><tr key={result.symbols[i]}><th>{result.symbols[i]}</th>{row.map((v,j)=><td key={j} style={{background:v>=0?`rgba(50,160,145,${Math.abs(v)*.65})`:`rgba(214,105,113,${Math.abs(v)*.65})`}}>{v.toFixed(2)}</td>)}</tr>)}</tbody></table></div><p>Positive correlations move together historically; negative correlations can help offset risk.</p></div><div className="pi-panel"><h3>Principal components</h3>{result.pca.explained_variance_ratio.map((v,i)=><div className="pi-factor" key={i}><span>PC{i+1}</span><div><i style={{width:`${v*100}%`}}/></div><span>{pct(v)}</span></div>)}</div></>}
          {result.forecast.status!=='not_requested'&&<div className="pi-panel"><span className="pi-kicker">03 / AI RISK INTELLIGENCE</span><h3>Next 21-session volatility forecast</h3>{result.forecast.status==='unavailable'?<p role="status">{result.forecast.reason}</p>:<><p>Random Forest · {result.forecast.origin} · {result.forecast.training_origins} matured training origins. Uses expanding history through the analysis date, not the selected classical estimation window. Forecasts annualized RMS risk, not asset prices.</p><div className="pi-scroll"><table><thead><tr><th>Asset</th><th>RF forecast</th><th>21-day baseline</th><th>63-day baseline</th></tr></thead><tbody>{result.forecast.assets?.map(a=><tr key={a.symbol}><th>{a.symbol}</th><td>{pct(a.forecast)}</td><td>{pct(a.persistence21)}</td><td>{pct(a.persistence63)}</td></tr>)}</tbody></table></div>{result.forecast.explanation&&<><h4>Why {result.forecast.explanation.symbol}?</h4><p>Reference {pct(result.forecast.explanation.base)} → forecast {pct(result.forecast.explanation.prediction)}. Signed contributions to annualized volatility:</p>{Object.entries(result.forecast.explanation.contributions).sort((a,b)=>Math.abs(b[1])-Math.abs(a[1])).map(([name,v])=><div className="pi-attribution" key={name}><span>{name}</span><div><i style={{width:`${Math.min(Math.abs(v)*500,100)}%`,background:v<0?'#70bfb5':'#e69b85'}}/></div><strong>{v>=0?'+':''}{(v*100).toFixed(2)} pp</strong></div>)}<p>Exact finite-background Shapley decomposition; not a causal explanation.</p></>}<h4>Forecast-based GMV (separate risk model)</h4><p>Estimated annualized RMS-scale volatility: {pct(result.forecast.hybrid?.estimated_volatility)}.</p><div className="pi-scroll"><table><tbody>{Object.entries(result.forecast.hybrid?.weights??{}).map(([s,w])=><tr key={s}><th>{s}</th><td>{pct(w)}</td></tr>)}</tbody></table></div></>}</div>}
          <div className="pi-panel"><h3>Data &amp; methodology</h3><p>{result.provenance.kind} · {result.provenance.first_valid_return}–{result.provenance.last_valid_return} · {result.provenance.valid_returns}/{result.provenance.window_sessions} usable sessions · {result.provenance.annualization} annualization.</p><p>{result.provenance.price_basis_note}</p>{detail==='quantitative'&&<><p>μ = 252 × mean(r); Σ = 252 × sample covariance(r); σ = √(wᵀΣw); Sharpe = (wᵀμ − rf)/σ.</p><p>Solver certificate gap: {result.objective.solver_certificate_gap?.toExponential(3)}.</p><p>As-of fingerprint: <code>{result.provenance.as_of_sha256}</code></p><p>Training label cutoff: {result.forecast.last_training_target_end??'Not fitted'}</p><p>Training fingerprint: <code>{result.forecast.training_sha256??'Not fitted'}</code></p><p>Excluded return dates: {result.provenance.excluded_return_dates.join(', ')||'None in window'}</p></>}{result.warnings.map(w=><p key={w}>• {w}</p>)}</div>
        </>}
      </section>
    </div>
  </div>
}

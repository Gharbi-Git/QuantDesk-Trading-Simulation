import type { Bar } from './marketApi'
import './instrumentExplorer.css'

// Visualize only immutable-dataset bars. Never mix currencies or synthesize prices.
export default function VerifiedBarsChart({bars}:{bars:Bar[]}) {
  const currencies=[...new Set(bars.map(b=>b.currency))]
  return <div className="ix-charts">{currencies.map(currency=>{
    const points=bars.filter(b=>b.currency===currency&&Number.isFinite(b.close)).sort((a,b)=>a.startUtc.localeCompare(b.startUtc)).slice(-120)
    if(!points.length)return null
    const min=Math.min(...points.map(x=>x.close)),max=Math.max(...points.map(x=>x.close))
    const spread=max-min
    return <section className="ix-chart" key={currency} aria-label={'Verified closing prices in '+currency}>
      <h4>Verified close · {currency}</h4>
      <p>{points.length} most recent returned bars · relative scale {min}–{max} {currency}</p>
      <div className="ix-chart-grid">{points.map(p=><span className="ix-chart-bar" key={p.startUtc} style={{height:spread===0?'50%':(8+92*(p.close-min)/spread)+'%'}} title={p.startUtc+' · '+p.close+' '+currency}/>)}</div>
      <div className="ix-chart-labels"><span>{points[0].startUtc.slice(0,16)} UTC</span><span>{points[points.length-1].startUtc.slice(0,16)} UTC</span></div>
    </section>
  })}</div>
}

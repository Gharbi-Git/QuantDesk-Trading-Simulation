export type Bar = { date: string; open: number|null; high: number|null; low: number|null; close: number; volume: number | null; timeUtc?: string|null }
export type Series = { exchange: string; symbol: string; name: string; region: string; kind: string; currency: string; sector: string | null; source: string; sourceUrl: string; priceBasis: string; bars: Bar[]; interval?: "1d"|"1h"; retrievedAt?:string|null; feedStatus?:string }
export type Article = { title: string; url: string; publisher: string; region: string; language: string | null; timestamp: string; timeKind: string; source: string }
export type Option = { exchange: string; underlying: string; contract: string; region: string; currency: string; date: string; expiry: string; right: string; strike: number; bid: number|null; ask: number|null; last: number|null; volume: number|null; openInterest: number|null; impliedVolatility: number|null; delta: number|null; gamma: number|null; theta: number|null; vega: number|null; rho: number|null; source: string; sourceUrl: string }
export type FundamentalReport = { exchange:string;symbol:string;kind:string;period:string;date:string;currency:string;source:string;values:Record<string,number|null> }
export type Feed = { key: string; status: string; lastAttemptUtc: string|null; lastSuccessUtc: string|null; data: { series: Series[]; news: Article[]; options: Option[]; fundamentals?: FundamentalReport[] }|null }
export const instrumentKey = (s: Series) => [s.exchange,s.symbol,s.kind,s.currency].join('|')
export const barTime=(b:Bar|undefined)=>b?.timeUtc??b?.date??""
export const observation=(b:Bar|undefined)=>b?.timeUtc?`${new Date(b.timeUtc).toISOString().slice(0,16).replace("T"," ")} UTC start`:b?.date??"—"
export const intervalLabel=(s:Series)=>s.interval==="1h"?"1h candle":"Daily observation"
export function performance(s: Series) {
  const last = s.bars.at(-1), previous = s.bars.at(-2)
  return { last, previous, change: last && previous && previous.close>0 ? 100*(last.close/previous.close-1):null }
}
export function combine(feeds: Feed[]) {
  const series = new Map<string,Series>(), news = new Map<string,Article>(), options = new Map<string,Option>(), fundamentals = new Map<string,FundamentalReport>()
  // Preserve one coherent price series, never stitch incompatible providers or adjusted bases.
  for(const f of [...feeds].sort((a,b)=>(a.lastSuccessUtc??'').localeCompare(b.lastSuccessUtc??''))) {
    for(const s of f.data?.series??[]) {const key=instrumentKey(s);const old=series.get(key); if(!old || barTime(s.bars.at(-1)) >= barTime(old.bars.at(-1))) series.set(key,f.lastSuccessUtc?{...s,retrievedAt:f.lastSuccessUtc,feedStatus:f.status}:s)}
    for(const n of f.data?.news??[]) news.set(n.region+'|'+n.url,n)
    for(const report of f.data?.fundamentals??[]) fundamentals.set([report.exchange,report.symbol,report.kind,report.period,report.date,report.currency].join("|"),report)
    for(const o of f.data?.options??[]) options.set([o.exchange,o.contract,o.date].join('|'),o)
  }
  return {series:[...series.values()],news:[...news.values()].sort((a,b)=>Date.parse(b.timestamp)-Date.parse(a.timestamp)),options:[...options.values()],fundamentals:[...fundamentals.values()]}
}
// Only rank equities from the latest observation date within each exchange. No full-market coverage claim.
export function movers(series: Series[]) {
  const equities=series.filter(s=>s.kind==='Equity');const latest=new Map<string,string>()
  for(const s of equities){const d=s.bars.at(-1)?.date;if(d && d>(latest.get(s.exchange)??''))latest.set(s.exchange,d)}
  const comparable=equities.filter(s=>s.bars.at(-1)?.date===latest.get(s.exchange)).map(s=>({s,...performance(s)}))
  return { gainers: comparable.filter(x=>x.change!==null&&x.change>0).sort((a,b)=>b.change!-a.change!), losers:comparable.filter(x=>x.change!==null&&x.change<0).sort((a,b)=>a.change!-b.change!), active:comparable.filter(x=>x.last?.volume!=null).sort((a,b)=>b.last!.volume!-a.last!.volume!), advancing:comparable.filter(x=>x.change!==null&&x.change>0).length, declining:comparable.filter(x=>x.change!==null&&x.change<0).length, flat:comparable.filter(x=>x.change===0).length, missing:comparable.filter(x=>x.change===null).length }
}
export const number = (v:number|null|undefined, digits=2)=>v==null||!Number.isFinite(v)?'—':v.toLocaleString('en-US',{maximumFractionDigits:digits,minimumFractionDigits:digits})
export const percent = (v:number|null)=>v===null?'—':`${v>0?'+':''}${number(v)}%`
export const tone=(v:number|null)=>v===null||v===0?'neutral':v>0?'up':'down'

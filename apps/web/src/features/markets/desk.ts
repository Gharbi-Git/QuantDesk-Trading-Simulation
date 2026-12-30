import type { Series } from './marketData'
import { instrumentKey, performance } from './marketData'
export type Region = 'All markets' | 'Tunisia' | 'Worldwide'
export const inRegion = (s: {region:string}, region:Region) => region==='All markets'||s.region===region
export const quoteDigits = (s:Series) => s.kind==='FX'?5:s.kind==='Crypto'&&((s.bars.at(-1)?.close??1)<1)?6: s.currency==='TND'?3:2
export function initialWatch(series:Series[]):string[] {
 const preferred=['AAPL','MSFT','NVDA','SPY','EUR/USD','USD/TND','TUNINDEX','TUNINDEX20','BTC/USD','ETH/USD','SOL/USD']
 return preferred.flatMap(symbol=>series.filter(s=>s.symbol===symbol).slice(0,1).map(instrumentKey))
}
export function parseWatch(raw:string|null):string[]|null {
 if(raw===null)return null
 try{const v:unknown=JSON.parse(raw);return Array.isArray(v)?[...new Set(v.filter((x):x is string=>typeof x==='string'&&x.length<=256))].slice(0,200):null}catch{return null}
}
export function focusedSeries(series:Series[],key:string|null):Series|undefined {
 return series.find(s=>instrumentKey(s)===key)??series.find(s=>s.symbol==='AAPL')??series.find(s=>s.kind==='Index')??series.find(s=>s.kind==='Equity')??series[0]
}

// Compare only latest recorded dates within each exchange and one price basis.
export function sectorPerformance(series:Series[]) {
 const equities=series.filter(s=>s.kind==='Equity'),latest=new Map<string,string>()
 for(const s of equities){const date=s.bars.at(-1)?.date;if(date&&date>(latest.get(s.exchange)??''))latest.set(s.exchange,date)}
 const groups=new Map<string,{sector:string;exchange:string;date:string;basis:string;count:number;sum:number}>()
 for(const s of equities){const p=performance(s);if(!s.sector||!p.last||p.last.date!==latest.get(s.exchange)||p.change===null)continue
  const key=[s.exchange,s.sector,p.last.date,s.priceBasis].join('|'),g=groups.get(key)??{sector:s.sector,exchange:s.exchange,date:p.last.date,basis:s.priceBasis,count:0,sum:0};g.count++;g.sum+=p.change;groups.set(key,g)}
 return [...groups.values()].map(g=>({...g,change:g.sum/g.count})).sort((a,b)=>a.exchange.localeCompare(b.exchange)||a.sector.localeCompare(b.sector))
}

export const quoteUnit=(s:Series)=>s.kind==='Index'?'pts':s.currency

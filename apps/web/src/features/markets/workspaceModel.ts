import type {Article,Series} from './marketData'
const norm=(value:string)=>value.normalize('NFD').replace(/[\u0300-\u036f]/g,'').toLowerCase().trim()
export function findInstruments(series:Series[],query:string){
 const q=norm(query);if(!q)return []
 const score=(s:Series)=>norm(s.symbol)===q?0:norm(s.symbol).startsWith(q)?1:2
 return series.filter(s=>q.split(/\s+/).every(t=>norm([s.symbol,s.name,s.exchange,s.region,s.kind,s.sector??''].join(' ')).includes(t))).sort((a,b)=>score(a)-score(b)||a.symbol.localeCompare(b.symbol)).slice(0,12)
}
export function filterNews(articles:Article[],scope:'All'|'Tunisia'|'Worldwide',query:string){
 const q=norm(query),seen=new Set<string>()
 return [...articles].sort((a,b)=>Date.parse(b.timestamp)-Date.parse(a.timestamp)).filter(n=>{
  if(scope!=='All'&&n.region!==scope)return false
  if(!norm(n.title+' '+n.publisher).includes(q)||!Number.isFinite(Date.parse(n.timestamp)))return false
  try{const url=new URL(n.url);if(!['http:','https:'].includes(url.protocol)||url.username||url.password)return false}catch{return false}
  if(seen.has(n.url))return false;seen.add(n.url);return true
 })
}

import {useState} from 'react'
import type {Article,Feed,Series} from './marketData'
import {instrumentKey,number,performance,percent,tone} from './marketData'
import {quoteDigits,quoteUnit} from './desk'
import type {Region} from './desk'
import {findInstruments,filterNews} from './workspaceModel'

export function MarketSearch({series,onSelect}:{series:Series[];onSelect:(s:Series)=>void}){
 const [query,setQuery]=useState(''),[open,setOpen]=useState(false)
 const results=findInstruments(series,query)
 const choose=(s:Series)=>{onSelect(s);setQuery('');setOpen(false)}
 return <div className="mk-global-search" onBlur={e=>{if(!e.currentTarget.contains(e.relatedTarget))setOpen(false)}}>
  <label className="mk-search-label"><span aria-hidden="true">⌕</span><input type="search" aria-label="Search all markets" aria-controls="mk-global-results" aria-expanded={open&&!!query.trim()} placeholder="Search any symbol, company, exchange or sector…" value={query} onFocus={()=>setOpen(true)} onChange={e=>{setQuery(e.target.value);setOpen(true)}} onKeyDown={e=>{if(e.key==='Escape')setOpen(false);if(e.key==='Enter'&&results[0]){e.preventDefault();choose(results[0])}}}/><small>ALL MARKETS</small></label>
  {open&&query.trim()&&<div id="mk-global-results" className="mk-search-results"><small>{results.length?'Matching connected instruments':'No connected instruments match your search.'}</small>{results.map(s=><button key={instrumentKey(s)} onClick={()=>choose(s)}><span><strong>{s.symbol}</strong><small>{s.name} · {s.exchange} · {s.region}</small></span><span><strong>{number(performance(s).last?.close,quoteDigits(s))} {quoteUnit(s)}</strong><small className={tone(performance(s).change)}>{percent(performance(s).change)}</small></span></button>)}</div>}
 </div>
}
export function MarketSessionStrip({series}:{series:Series[]}){
 const dates=series.map(s=>performance(s).last?.date).filter((d):d is string=>!!d).sort()
 const venues=new Set(series.map(s=>s.exchange))
 return <div className="mk-session-strip"><span><strong>{series.length}</strong> connected instruments</span><span><strong>{venues.size}</strong> venues</span><span>Latest observation <strong>{dates.at(-1)??'—'}</strong></span><span>Historical research · not live execution</span></div>
}
const tunisLinks=[['Official news','https://bvmt.com.tn/fr/actualites'],['Issuer disclosures','https://bvmt.com.tn/fr/actualites-emetteurs'],['Notices & decisions','https://bvmt.com.tn/fr/avis-decisions']]
export function MarketNews({articles,feeds,region,compact=false,onMore}:{articles:Article[];feeds:Feed[];region:Region;compact?:boolean;onMore?:()=>void}){
 const [query,setQuery]=useState(''),[scope,setScope]=useState<'All'|'Tunisia'|'Worldwide'>('All')
 const effective=region==='All markets'?scope:region
 const rows=filterNews(articles,effective,query)
 const relevantFeeds=feeds.filter(f=>(f.key.startsWith('news-marketaux-')&&(effective==='All'||f.key.endsWith(effective==='Tunisia'?'-tn':'-global')))||(f.key==='news-tunisia-import'&&effective!=='Worldwide'))
 return <section className="mk-panel mk-news"><div className="mk-heading"><div><small className="mk-kicker">RESEARCH / HEADLINES</small><h2>Market news</h2></div>{compact?<button onClick={onMore}>All headlines ↗</button>:<small>Provider headlines · original publishers</small>}</div>
 <div className="mk-news-controls">{region==='All markets'&&!compact&&<div className="mk-tabs">{(['All','Tunisia','Worldwide'] as const).map(s=><button key={s} aria-pressed={scope===s} onClick={()=>setScope(s)}>{s}</button>)}</div>}{!compact&&<input type="search" aria-label="Search headlines" placeholder="Search headlines or publisher" value={query} onChange={e=>setQuery(e.target.value)}/>}</div>
 {relevantFeeds.some(f=>f.status!=='Ready')&&<p className="mk-note">A news refresh is pending or unavailable. Retained headlines may be older.</p>}
 {rows.length?<div className="mk-news-list">{rows.slice(0,compact?4:100).map(n=><article key={n.region+'|'+n.url}><small>{n.publisher} · {n.region} · {n.source}</small><a href={n.url} target="_blank" rel="noopener noreferrer">{n.title} <span aria-hidden="true">↗</span></a><small>{n.timeKind} {new Date(n.timestamp).toLocaleString()} {n.language?`· ${n.language}`:''}</small></article>)}</div>:<div className="mk-flat-empty"><strong>{query?'No matching headlines':relevantFeeds.length?'No headlines returned for this selection':'News feed not connected'}</strong><p>{query?'Try another publisher or keyword.':relevantFeeds.length?'Use the original sources below or check Data sources & coverage.':'Enable the optional Marketaux feed or an authorized Tunisia headline import. Original publisher links remain available.'}</p></div>}
 <div className="mk-source-links">{(effective==='Worldwide'?[['Marketaux financial news','https://www.marketaux.com/']]:effective==='All'?[...tunisLinks,['Marketaux financial news','https://www.marketaux.com/']]:tunisLinks).map(([label,url])=><a key={url} href={url} target="_blank" rel="noopener noreferrer">{label} ↗</a>)}</div>
 <p className="mk-note">News is informational, not a trade signal. Global headlines are not necessarily specific to the selected instrument.</p></section>
}

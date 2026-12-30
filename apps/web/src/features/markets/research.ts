import type { Series, Bar } from './marketData'
import { performance, instrumentKey, barTime } from './marketData'
export type Sort = 'symbol'|'change'|'volume'|'date'
export function screen(series:Series[],query:string,exchange:string,sector:string,sort:Sort,descending:boolean){
 const q=query.trim().toLowerCase(); const list=series.filter(s=>(!exchange||s.exchange===exchange)&&(!sector||s.sector===sector)&&`${s.symbol} ${s.name} ${s.exchange} ${s.sector??''}`.toLowerCase().includes(q))
 const value=(s:Series):string|number|null=>sort==='symbol'?s.symbol:sort==='change'?performance(s).change:sort==='volume'?s.bars.at(-1)?.volume??null:barTime(s.bars.at(-1))||null
 return list.sort((a,b)=>{const x=value(a),y=value(b);if(x===null||y===null)return x===y?instrumentKey(a).localeCompare(instrumentKey(b)):x===null?1:-1;const cmp=typeof x==='number'&&typeof y==='number'?x-y:String(x).localeCompare(String(y));return (descending?-cmp:cmp)||instrumentKey(a).localeCompare(instrumentKey(b))})
}
export function research(bars:Bar[]){
 const last=bars.at(-1);const first=bars[0];const returns=bars.slice(1).map((b,i)=>Math.log(b.close/bars[i].close));const mean=returns.length?returns.reduce((a,b)=>a+b,0)/returns.length:0
 return {change:last&&first&&bars.length>1?100*(last.close/first.close-1):null,high:bars.length&&bars.every(b=>b.high!==null)?Math.max(...bars.map(b=>b.high!)):null,low:bars.length&&bars.every(b=>b.low!==null)?Math.min(...bars.map(b=>b.low!)):null,volatility:returns.length>=2?100*Math.sqrt(returns.reduce((a,b)=>a+(b-mean)**2,0)/(returns.length-1)):null,sma:bars.length>=20?bars.slice(-20).reduce((a,b)=>a+b.close,0)/20:null}
}
export function optionProfit(right:'Call'|'Put',strike:number,premium:number,multiplier:number,spot:number){
 if(![strike,premium,multiplier,spot].every(Number.isFinite)||strike<=0||premium<0||multiplier<=0||!Number.isInteger(multiplier)||spot<0||[strike,premium,multiplier,spot].some(v=>v>1e12))return null
 return multiplier*(Math.max(0,right==='Call'?spot-strike:strike-spot)-premium)
}

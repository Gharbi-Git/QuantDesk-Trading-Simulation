import type { ArenaMarket, DepthLevel } from './tradingView'
import type { Activity, Print } from './workstation'

// Pure, read-only numerical functions. No exchange commands or persistence.
export type Observation = { step: number; price: number; atUtc: string }
export type Book = NonNullable<ArenaMarket['book']>
export type Side = 'Buy' | 'Sell'
const positive = (x: number) => Number.isFinite(x) && x > 0
const mean = (x: number[]) => x.reduce((s,v)=>s+v,0)/x.length
const validPoint = (p: Observation) => Number.isSafeInteger(p.step) && p.step>=0 && positive(p.price) && Number.isFinite(Date.parse(p.atUtc))
// Never bridge a missing market step, a duplicate, or a non-increasing timestamp.
// Use the latest consecutive suffix; step intervals are market-policy observations, not exchange trades.
export function contiguousObservations(points: readonly Observation[]): Observation[] {
  const out: Observation[]=[]
  for (const p of points) {
    if (!validPoint(p)) { out.length=0; continue }
    const previous=out.at(-1)
    if(previous && (p.step!==previous.step+1 || Date.parse(p.atUtc)<=Date.parse(previous.atUtc))) out.length=0
    out.push(p)
  }
  return out
}
export function sampleDeviation(values: number[]): number | null {
  if(values.length<2 || !values.every(Number.isFinite))return null
  const m=mean(values)
  const s=Math.sqrt(values.reduce((a,v)=>a+(v-m)**2,0)/(values.length-1))
  return Number.isFinite(s)?s:null
}
export function pearson(x:number[],y:number[]):number|null {
  if(x.length!==y.length||x.length<3||!x.every(Number.isFinite)||!y.every(Number.isFinite))return null
  const a=mean(x),b=mean(y);let xx=0,yy=0,xy=0
  for(let i=0;i<x.length;i++){const u=x[i]-a,v=y[i]-b;xx+=u*u;yy+=v*v;xy+=u*v}
  const r=xy/Math.sqrt(xx*yy)
  return Number.isFinite(r)?Math.max(-1,Math.min(1,r)):null
}
export function distribution(values:number[],bins=10){
  if(!values.length||!values.every(Number.isFinite)||!Number.isInteger(bins)||bins<1||bins>50)return []
  const lo=Math.min(...values),hi=Math.max(...values)
  if(lo===hi)return [{lo,hi,count:values.length}]
  const w=(hi-lo)/bins
  if(!positive(w))return []
  const result=Array.from({length:bins},(_,i)=>({lo:lo+i*w,hi:i===bins-1?hi:lo+(i+1)*w,count:0}))
  for(const v of values)result[Math.max(0,Math.min(bins-1,Math.floor((v-lo)/w)))].count++
  return result
}
export function statistics(points:readonly Observation[],window:number){
  if(!Number.isSafeInteger(window)||window<2||window>250)throw new Error('Invalid observation window')
  const all=contiguousObservations(points), values=all.slice(-(window+1)),prices=values.map(p=>p.price)
  const returns=prices.slice(1).map((v,i)=>Math.log(v)-Math.log(prices[i]))
  const ready=returns.length===window
  const latestReturn=returns.at(-1)??null
  const vol=ready?sampleDeviation(returns):null
  const priceWindow=prices.slice(-window),sd=priceWindow.length===window?sampleDeviation(priceWindow):null
  const z=sd!==null&&sd>0?(priceWindow.at(-1)!-mean(priceWindow))/sd:null
  // Descriptive central moments (not bias-corrected estimates); minimum 20 returns.
  const m=returns.length?mean(returns):0, m2=returns.length?mean(returns.map(r=>(r-m)**2)):0
  const moments=ready&&returns.length>=20&&m2>0
  const skew=moments?mean(returns.map(r=>(r-m)**3))/m2**1.5:null
  const kurtosis=moments?mean(returns.map(r=>(r-m)**4))/m2**2-3:null
  return {observations:all.length,returns,returnSeries:returns.map((value,i)=>({atUtc:values[i+1].atUtc,value})),windowReady:ready,latestReturn,volatility:vol,zScore:z,
    rateOfChange:ready?prices.at(-1)!/prices[0]-1:null,realizedVariance:ready?returns.reduce((s,r)=>s+r*r,0):null,
    skewness:skew,excessKurtosis:kurtosis,autocorrelation:ready&&returns.length>=10?pearson(returns.slice(0,-1),returns.slice(1)):null,
    histogram:distribution(returns),fromUtc:values[0]?.atUtc??null,toUtc:values.at(-1)?.atUtc??null}
}
export function rollingStatistics(points:readonly Observation[],window:number){
  const all=contiguousObservations(points)
  return all.slice(-120).map((p,i,a)=>{
    const end=all.length-a.length+i+1
    const s=statistics(all.slice(Math.max(0,end-window-1),end),window)
    return {atUtc:p.atUtc,volatility:s.volatility,zScore:s.zScore}
  })
}
function validLevels(levels:DepthLevel[],side:'bid'|'ask'){
  return Array.isArray(levels)&&levels.length<=10&&levels.every((l,i)=>positive(l.price)&&Number.isSafeInteger(l.quantity)&&l.quantity>0&&(!i||(side==='bid'?l.price<levels[i-1].price:l.price>levels[i-1].price)))
}
export function validBook(book:Book){
  return Number.isSafeInteger(book.sequence)&&book.sequence>=0&&validLevels(book.bids,'bid')&&validLevels(book.asks,'ask')&&(!book.bids.length||!book.asks.length||book.bids[0].price<book.asks[0].price)
}
export function liquidity(book:Book){
  if(!validBook(book))return null
  const bid=book.bids[0],ask=book.asks[0],bidDepth=book.bids.reduce((s,l)=>s+l.quantity,0),askDepth=book.asks.reduce((s,l)=>s+l.quantity,0)
  const mid=bid&&ask?(bid.price+ask.price)/2:null
  return {bestBid:bid?.price??null,bestAsk:ask?.price??null,mid,bidDepth,askDepth,
    spread:mid!==null?ask.price-bid.price:null,spreadBps:mid!==null?(ask.price-bid.price)/mid*10000:null,
    microprice:mid!==null?(ask.price*bid.quantity+bid.price*ask.quantity)/(bid.quantity+ask.quantity):null,
    imbalance:bidDepth+askDepth?(bidDepth-askDepth)/(bidDepth+askDepth):null}
}
export type BookSample = {sequence:number;receivedAt:number;spreadBps:number|null;imbalance:number|null}
// The journal sequence is not a unique quote timestamp. Sample successful polls,
// including unchanged books, once per browser receipt; never invent missed updates.
export function appendBookSample(old:BookSample[],book:Book,receivedAt:number):BookSample[]{
  const d=liquidity(book),last=old.at(-1)
  if(!d||!Number.isFinite(receivedAt)||receivedAt<0||last&&receivedAt<=last.receivedAt)return old
  const base=last&&book.sequence<last.sequence?[]:old
  return [...base,{sequence:book.sequence,receivedAt,spreadBps:d.spreadBps,imbalance:d.imbalance}].slice(-120)
}
export function simulateDepth(book:Book,side:Side,quantity:number,limit:number|null){
  if(!validBook(book)||!['Buy','Sell'].includes(side)||!Number.isSafeInteger(quantity)||quantity<1||quantity>100000||limit!==null&&!positive(limit))return null
  const levels=side==='Buy'?book.asks:book.bids, best=levels[0]?.price??null, depth=levels.reduce((s,l)=>s+l.quantity,0)
  let remaining=quantity,notional=0
  const fills=levels.map(l=>{const eligible=limit===null||(side==='Buy'?l.price<=limit:l.price>=limit),fill=eligible?Math.min(remaining,l.quantity):0;remaining-=fill;notional+=fill*l.price;return {...l,fill}})
  const filled=quantity-remaining,average=filled?notional/filled:null,mid=liquidity(book)!.mid,sign=side==='Buy'?1:-1
  return {fills,filled,remaining,notional,average,fillRatio:filled/quantity,depthConsumed:depth?filled/depth:null,
    slippageBps:average!==null&&best!==null?sign*(average-best)/best*10000:null,
    midpointCostBps:average!==null&&mid!==null?sign*(average-mid)/mid*10000:null}
}
// Verified settled prints only, within (from, to]. Not a mark-price approximation.
export function rollingTradeVwap(prints:readonly Print[],from:string,to:string){
  const start=Date.parse(from),end=Date.parse(to)
  if(!Number.isFinite(start)||!Number.isFinite(end)||end<=start)return null
  let notional=0,quantity=0;const seen=new Set<number>()
  for(const p of prints){const at=Date.parse(p.atUtc);if(!(at>start&&at<=end))continue
    if(!Number.isSafeInteger(p.sequence)||p.sequence<1||seen.has(p.sequence)||!positive(p.price)||!Number.isSafeInteger(p.quantity)||p.quantity<=0)return null
    seen.add(p.sequence);notional+=p.price*p.quantity;quantity+=p.quantity}
  return quantity?{vwap:notional/quantity,quantity}:null
}
// Per-player fills joined to own durable order IDs. Never treat a limit as an arrival quote.
export function executionQuality(activity:Activity){
  const orders=new Map(activity.orders.map(o=>[o.orderId,o]))
  if(orders.size!==activity.orders.length)return null
  let qty=0,improvement=0,benchmark=0,latency=0,ownPrints=0;const first=new Map<string,number>(),seen=new Set<number>()
  const accepted=activity.orders.filter(o=>o.decision==='Accepted')
  if(accepted.some(o=>!Number.isSafeInteger(o.quantity)||o.quantity<=0))return null
  const requested=accepted.reduce((s,o)=>s+o.quantity,0),byOrder=new Map<string,number>()
  for(const p of activity.prints){if(p.yourSide===null)continue
    const o=p.yourOrderId?orders.get(p.yourOrderId):undefined,dt=o?Date.parse(p.atUtc)-Date.parse(o.admittedAtUtc):NaN
    if(!o||o.decision!=='Accepted'||o.side!==p.yourSide||!positive(o.limitPrice)||!positive(p.price)||!Number.isSafeInteger(p.quantity)||p.quantity<=0||!Number.isSafeInteger(p.sequence)||p.sequence<1||seen.has(p.sequence)||!Number.isFinite(dt)||dt<0)return null
    seen.add(p.sequence);const filled=(byOrder.get(o.orderId)??0)+p.quantity;if(filled>o.quantity)return null;byOrder.set(o.orderId,filled)
    const edge=(o.side==='Buy'?o.limitPrice-p.price:p.price-o.limitPrice);if(edge< -1e-8)return null
    qty+=p.quantity;improvement+=edge*p.quantity;benchmark+=o.limitPrice*p.quantity;latency+=dt*p.quantity;ownPrints++
    first.set(o.orderId,Math.min(first.get(o.orderId)??Infinity,dt))
  }
  return {acceptedOrders:accepted.length,ownPrints,filledShares:qty,fillRatio:requested?qty/requested:null,
    limitImprovementUsd:qty?improvement:null,limitImprovementBps:benchmark?improvement/benchmark*10000:null,
    weightedAdmissionToFillMs:qty?latency/qty:null,meanFirstFillMs:first.size?mean([...first.values()]):null}
}

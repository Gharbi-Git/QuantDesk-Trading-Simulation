import { ArenaHttpError, isUuid } from './lobbyApi'
export type Print = { atUtc: string; sequence: number; price: number; quantity: number; yourSide: 'Buy' | 'Sell' | null; yourOrderId: string | null }
export type ActivityOrder = { orderId: string; admittedAtUtc: string; side: 'Buy' | 'Sell'; quantity: number; limitPrice: number; filledQuantity: number; status: string; decision: string; cancellationDecision: string | null }
export type Activity = { matchId: string; startsAtUtc: string; endsAtUtc: string; completed: boolean; checkpoint: number; prints: Print[]; orders: ActivityOrder[] }
export async function readActivity(matchId: string, signal: AbortSignal, fetcher: typeof fetch = fetch): Promise<Activity> {
  if (!isUuid(matchId)) throw new Error('Invalid match.')
  const r = await fetcher(`/api/arena/matches/${matchId}/activity`, { credentials:'same-origin', cache:'no-store', redirect:'error',signal })
  if (!r.ok) throw new ArenaHttpError(r.status)
  const a = await r.json() as Activity
  const start = Date.parse(a.startsAtUtc), end = Date.parse(a.endsAtUtc)
  if(a.matchId!==matchId || !Number.isFinite(start)|| !Number.isFinite(end)||end<=start||end-start>3600000||typeof a.completed!=='boolean'||!Number.isSafeInteger(a.checkpoint)||a.checkpoint<0||!Array.isArray(a.prints)||!Array.isArray(a.orders)||
    a.prints.some(p=>!Number.isSafeInteger(p.sequence)||p.sequence<1||!Number.isFinite(p.price)||p.price<=0||!Number.isSafeInteger(p.quantity)||p.quantity<=0||!(Date.parse(p.atUtc)>=start&&Date.parse(p.atUtc)<end)||![null,'Buy','Sell'].includes(p.yourSide))||new Set(a.prints.map(p=>p.sequence)).size!==a.prints.length||
    a.orders.some(o=>!isUuid(o.orderId)||!Number.isFinite(Date.parse(o.admittedAtUtc))||!['Buy','Sell'].includes(o.side)||!Number.isSafeInteger(o.quantity)||o.quantity<=0||!Number.isFinite(o.limitPrice))) throw new Error('Invalid activity history.')
  return a
}
export type PricePoint = { price:number; atUtc:string }
export type Candle = { time:number; open:number; high:number; low:number; close:number; volume:number }
export function candles(points: PricePoint[], prints: Print[], start: number, interval: number): Candle[] {
  const width=interval*1000, buckets=new Map<number,Candle>()
  if(!Number.isFinite(start)||!Number.isFinite(width)||width<=0)return []
  const bucket=(t:number)=>start+Math.floor((t-start)/width)*width
  for(const p of [...points].sort((a,b)=>Date.parse(a.atUtc)-Date.parse(b.atUtc))){
    const t=Date.parse(p.atUtc); if(!Number.isFinite(t)||t<start||!Number.isFinite(p.price)||p.price<=0)continue
    const k=bucket(t), c=buckets.get(k)
    if(c){c.high=Math.max(c.high,p.price);c.low=Math.min(c.low,p.price);c.close=p.price}else buckets.set(k,{time:k,open:p.price,high:p.price,low:p.price,close:p.price,volume:0})
  }
  for(const p of prints){const c=buckets.get(bucket(Date.parse(p.atUtc)));if(c)c.volume+=p.quantity}
  return [...buckets.values()].sort((a,b)=>a.time-b.time)
}
export type Layout = { mode:'standard'|'chart'|'execution'; chartWidth:number; height:number; interval:5|15|30|60; chart:'candles'|'line'; source:'reference'|'trades'; showVolume:boolean }
export const defaultLayout:Layout={mode:'standard',chartWidth:58,height:420,interval:15,chart:'candles',source:'reference',showVolume:true}
export function loadLayout(storage:Pick<Storage,'getItem'>,key:string):Layout {
  try { const p=JSON.parse(storage.getItem(key)??'null') as Partial<Layout>|null; if(!p)return {...defaultLayout}; return {mode:p.mode==='chart'||p.mode==='execution'?p.mode:'standard',chartWidth:typeof p.chartWidth==='number'&&Number.isFinite(p.chartWidth)?Math.min(75,Math.max(40,p.chartWidth)):58,height:typeof p.height==='number'&&Number.isFinite(p.height)?Math.min(700,Math.max(280,p.height)):420,interval:p.interval===5||p.interval===30||p.interval===60?p.interval:15,chart:p.chart==='line'?'line':'candles',source:p.source==='trades'?'trades':'reference',showVolume:p.showVolume!==false} } catch { return {...defaultLayout} }
}
export type TimelineRow = { from:number; to:number; buys:number; sells:number; volume:number; cash:number; shares:number; admissions:number; fills:Print[]; orders:ActivityOrder[] }
export function timeline(a:Activity, startingCash:number, interval:1|60):TimelineRow[] {
  const start=Date.parse(a.startsAtUtc),end=Date.parse(a.endsAtUtc), width=interval*1000, rows:TimelineRow[]=[]
  if(!Number.isFinite(start)||!Number.isFinite(end)||end<=start||end-start>3600000)return rows
  let cash=startingCash,shares=0
  const prints=[...a.prints].sort((x,y)=>Date.parse(x.atUtc)-Date.parse(y.atUtc)||x.sequence-y.sequence)
  for(let from=start;from<end;from+=width){const to=Math.min(end,from+width);const all=prints.filter(p=>Date.parse(p.atUtc)>=from&&Date.parse(p.atUtc)<to);const fills=all.filter(p=>p.yourSide!==null);const orders=a.orders.filter(o=>Date.parse(o.admittedAtUtc)>=from&&Date.parse(o.admittedAtUtc)<to);let buys=0,sells=0
    for(const f of fills){if(f.yourSide==='Buy'){buys+=f.quantity;cash-=f.price*f.quantity;shares+=f.quantity}else{sells+=f.quantity;cash+=f.price*f.quantity;shares-=f.quantity}}
    rows.push({from,to,buys,sells,volume:all.reduce((n,p)=>n+p.quantity,0),cash,shares,admissions:orders.length,fills,orders})
  }
  return rows
}

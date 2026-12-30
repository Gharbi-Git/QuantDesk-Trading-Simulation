import type { SimCandle, Tape } from './simulationApi'

/** Aggregate actual minute candles. Empty intervals remain absent. */
export function aggregateCandles(candles:readonly SimCandle[], interval:number):SimCandle[] {
  if(!Number.isInteger(interval)||interval<1)throw new Error('Invalid interval')
  const groups=new Map<number,SimCandle>()
  for(const c of [...candles].sort((a,b)=>a.step-b.step)){
    const step=Math.floor(c.step/interval)*interval, prior=groups.get(step)
    groups.set(step,prior?{step,open:prior.open,high:Math.max(prior.high,c.high),low:Math.min(prior.low,c.low),close:c.close,volume:prior.volume+c.volume}:{...c,step})
  }
  return [...groups.values()]
}
export function viewport(last:number,width:number,offset:number){
  const end=Math.max(0,last-Math.max(0,Math.min(last,offset)))
  return {start:Math.max(0,end-Math.max(1,width)+1),end}
}
export function bucketTrades<T extends Tape>(trades:readonly T[],step:number,interval:number):T[]{
  const start=Math.floor(step/interval)*interval
  return trades.filter(t=>t.step>=start&&t.step<start+interval).sort((a,b)=>a.sequence-b.sequence)
}
export function executionVwap(tape:readonly Tape[]):number|null{
  const volume=tape.reduce((s,t)=>s+t.quantity,0)
  return volume>0?tape.reduce((s,t)=>s+t.price*t.quantity,0)/volume:null
}

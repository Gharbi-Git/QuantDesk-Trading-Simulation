import type { Candle, Print } from './workstation'
export type Series = (number|null)[]
export function sma(values:number[], period:number):Series {
  if(!Number.isInteger(period)||period<1)throw new Error('Invalid indicator period')
  let sum=0; return values.map((v,i)=>{sum+=v;if(i>=period)sum-=values[i-period];return i+1<period?null:sum/period})
}
export function ema(values:number[],period:number):Series {
  const seed=sma(values,period),alpha=2/(period+1);let previous:number|null=null
  return values.map((v,i)=>{if(i+1<period)return null;previous=previous===null?seed[i]:previous+alpha*(v-previous);return previous})
}
export function bollinger(values:number[],period=20,multiplier=2){
  const middle=sma(values,period);const deviations=middle.map((m,i)=>m===null?null:Math.sqrt(values.slice(i-period+1,i+1).reduce((s,v)=>s+(v-m)**2,0)/period)*multiplier)
  return {middle,upper:middle.map((m,i)=>m===null?null:m+deviations[i]!),lower:middle.map((m,i)=>m===null?null:m-deviations[i]!)}
}
export function rsi(values:number[],period=14):Series {
  if(!Number.isInteger(period)||period<1)throw new Error('Invalid indicator period')
  let gain=0,loss=0;return values.map((v,i)=>{if(!i)return null;const d=v-values[i-1],g=Math.max(0,d),l=Math.max(0,-d);if(i<=period){gain+=g/period;loss+=l/period}else{gain=(gain*(period-1)+g)/period;loss=(loss*(period-1)+l)/period}return i<period?null:gain===0&&loss===0?50:loss===0?100:100-100/(1+gain/loss)})
}
export function atr(bars:Candle[],period=14):Series {
  if(!Number.isInteger(period)||period<1)throw new Error('Invalid indicator period')
  let avg=0;return bars.map((b,i)=>{const tr=i===0?b.high-b.low:Math.max(b.high-b.low,Math.abs(b.high-bars[i-1].close),Math.abs(b.low-bars[i-1].close));avg=i<period?avg+tr/period:(avg*(period-1)+tr)/period;return i+1<period?null:avg})
}
export function macd(values:number[]){
  const fast=ema(values,12),slow=ema(values,26),line=fast.map((v,i)=>v===null||slow[i]===null?null:v-slow[i]!),valid=line.filter((v):v is number=>v!==null),signalValues=ema(valid,9)
  let j=0;const signal=line.map(v=>v===null?null:signalValues[j++]);return {line,signal,histogram:line.map((v,i)=>v===null||signal[i]===null?null:v-signal[i]!)}
}
// Match-anchored VWAP from actual executions, not reference OHLC approximations.
// All settled prints prior to the end of each observed bar contribute once.
export function executionVwap(bars:Candle[],prints:Print[],start:number,interval:number):Series {
  const sorted=prints.filter(p=>Date.parse(p.atUtc)>=start).slice().sort((a,b)=>Date.parse(a.atUtc)-Date.parse(b.atUtc)||a.sequence-b.sequence)
  let i=0,notional=0,quantity=0;return bars.map(b=>{while(i<sorted.length&&Date.parse(sorted[i].atUtc)<b.time+interval*1000){const p=sorted[i++];notional+=p.price*p.quantity;quantity+=p.quantity}return quantity?notional/quantity:null})
}
export function stochastic(bars:Candle[],period=14):Series {
  if(!Number.isInteger(period)||period<1)throw new Error('Invalid indicator period')
  return bars.map((b,i)=>{if(i+1<period)return null;const w=bars.slice(i-period+1,i+1),hi=Math.max(...w.map(x=>x.high)),lo=Math.min(...w.map(x=>x.low));return hi===lo?null:100*(b.close-lo)/(hi-lo)})
}

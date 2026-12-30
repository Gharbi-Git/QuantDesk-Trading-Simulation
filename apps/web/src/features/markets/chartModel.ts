import type {Bar,Series} from './marketData'
import {barTime} from './marketData'
export const windows=['1D','5D','1M','3M','6M','YTD','1Y','All'] as const
export type WindowName=typeof windows[number]
export function windowBars(bars:Bar[],window:WindowName,offset=0):Bar[]{
 const end=Math.max(0,bars.length-Math.max(0,Math.floor(offset))),available=bars.slice(0,end)
 if(window==='All'||!available.length)return available
 const t=Date.parse(barTime(available.at(-1))),cutoff=new Date(t)
 if(window==='1D'||window==='5D')cutoff.setUTCDate(cutoff.getUTCDate()-(window==='1D'?1:5))
 else if(window==='YTD')cutoff.setUTCMonth(0,1),cutoff.setUTCHours(0,0,0,0)
 else {const months=window==='1M'?1:window==='3M'?3:window==='6M'?6:12;const day=cutoff.getUTCDate();cutoff.setUTCDate(1);cutoff.setUTCMonth(cutoff.getUTCMonth()-months);const last=new Date(Date.UTC(cutoff.getUTCFullYear(),cutoff.getUTCMonth()+1,0)).getUTCDate();cutoff.setUTCDate(Math.min(day,last))}
 return available.filter(b=>window==='YTD'?Date.parse(barTime(b))>=cutoff.getTime():Date.parse(barTime(b))>cutoff.getTime())
}
export type Indicator='SMA'|'EMA'|'Bands'|'RSI'|'MACD'|'ATR'
export const indicators:Indicator[]=['SMA','EMA','Bands','RSI','MACD','ATR']
export function preferences(raw:string|null):{mode:'Candles'|'Line';indicators:Indicator[]}{
 try{const p=JSON.parse(raw??'null');return {mode:p?.mode==='Line'?'Line':'Candles',indicators:Array.isArray(p?.indicators)?indicators.filter(i=>p.indicators.includes(i)):[]}}catch{return {mode:'Candles',indicators:[]}}
}
// Session guidance only; no holiday/early-close service. Never call this live exchange status.
export function sessionGuide(series:Series,now=new Date()):string {
 if(series.kind==='Crypto')return 'Digital asset market · normally 24/7; venue interruptions possible'
 const schedule:Record<string,[string,number,number]>={'NASDAQ':['America/New_York',570,960],'NYSE':['America/New_York',570,960],'NYSE ARCA':['America/New_York',570,960],'TSX':['America/Toronto',570,960],'XETRA':['Europe/Berlin',540,1050],'BSE':['Asia/Kolkata',555,930]}
 const item=schedule[series.exchange];if(!item)return 'Exchange session status not verified'
 try {const [zone,start,end]=item,parts=new Intl.DateTimeFormat('en-US',{timeZone:zone,weekday:'short',hour:'2-digit',minute:'2-digit',hourCycle:'h23'}).formatToParts(now),get=(k:string)=>parts.find(p=>p.type===k)?.value??'',minutes=Number(get('hour'))*60+Number(get('minute')),open=!['Sat','Sun'].includes(get('weekday'))&&minutes>=start&&minutes<end;return `Scheduled regular session: ${open?'within hours':'outside hours'} (${zone}; holidays not checked)`}catch{return 'Exchange session status not verified'}
}

import {expect,test} from 'vitest'
import {windowBars,preferences,sessionGuide} from './chartModel'
import {barTime,observation,combine,performance} from './marketData'
import type {Bar,Series,Feed} from './marketData'
import {research} from './research'
const bar=(date:string,timeUtc?:string):Bar=>({date,timeUtc,open:100,high:101,low:99,close:100,volume:null})
const hourly:Series={symbol:'BTC/USD',name:'Bitcoin',exchange:'COINBASE',kind:'Crypto',region:'Worldwide',currency:'USD',sector:null,source:'Test only',sourceUrl:'https://example.org',priceBasis:'Unadjusted',interval:'1h',bars:[bar('2026-12-01','2026-12-01T10:00:00Z'),bar('2026-12-01','2026-12-01T11:00:00Z')]}
test('candlesticks by default and only recognized preferences restored',()=>{expect(preferences(null)).toEqual({mode:'Candles',indicators:[]});expect(preferences('{"mode":"Line","indicators":["RSI","unknown","RSI"]}')).toEqual({mode:'Line',indicators:['RSI']})})
test('calendar month clamps month end and YTD includes January 1',()=>{const bars=['2025-12-31','2026-01-01','2026-02-27','2026-02-28','2026-03-01','2026-03-31'].map(d=>bar(d));expect(windowBars(bars,'1M').map(x=>x.date)).toEqual(['2026-03-01','2026-03-31']);expect(windowBars(bars,'YTD').length).toBe(5)})
test('hourly timestamps preserve distinct observations and calendar ranges',()=>{expect(windowBars(hourly.bars,'1D')).toHaveLength(2);expect(barTime(hourly.bars[0])).not.toBe(barTime(hourly.bars[1]));expect(observation(hourly.bars[0])).toContain('10:00');expect(windowBars(hourly.bars,'1D',1)).toHaveLength(1)})
test('cached retrieval time is distinct from observation time',()=>{const f:Feed={key:'coinbase-BTC-1h',status:'Unavailable',lastAttemptUtc:'2026-12-02T12:00:00Z',lastSuccessUtc:'2026-12-01T12:00:00Z',data:{series:[hourly],news:[],options:[]}};const s=combine([f]).series[0];expect(s.retrievedAt).toBe(f.lastSuccessUtc);expect(s.feedStatus).toBe('Unavailable');expect(performance(s).last?.timeUtc).toBe('2026-12-01T11:00:00Z')})
test('close-only indices have no fabricated window highs or lows',()=>{const b={...bar('2026-12-01'),open:null,high:null,low:null};expect(research([b]).high).toBeNull();expect(research([b]).low).toBeNull()})
test('session guide distinguishes weekday and weekend without claiming actual status',()=>{const stock={...hourly,exchange:'NASDAQ',kind:'Equity'};expect(sessionGuide(stock,new Date('2026-12-04T20:00:00Z'))).toContain('within hours');expect(sessionGuide(stock,new Date('2026-12-05T20:00:00Z'))).toContain('outside hours');expect(sessionGuide(stock)).toContain('holidays not checked')})

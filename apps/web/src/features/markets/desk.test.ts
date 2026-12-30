import {test,expect} from 'vitest'
import {focusedSeries,initialWatch,inRegion,parseWatch,quoteDigits,sectorPerformance} from './desk'
import {instrumentKey} from './marketData'
import type {Series} from './marketData'
const sample=(symbol:string,region='Worldwide',kind='Equity',currency='USD',close=110,date='2026-12-04'):Series=>({symbol,exchange:'TEST',name:symbol,region,kind,currency,sector:'Banking',source:'test',sourceUrl:'https://example.org',priceBasis:'Unadjusted',bars:[{date:'2026-12-01',open:100,high:100,low:100,close:100,volume:1},{date,open:close,high:close,low:close,close,volume:2}]})
test('default watchlist uses only observed instruments',()=>{const a=sample('AAPL'),fx=sample('USD/TND','Tunisia','FX','TND');expect(initialWatch([a,fx])).toEqual([instrumentKey(a),instrumentKey(fx)])})
test('saved empty watchlist stays empty; invalid input is rejected',()=>{expect(parseWatch('[]')).toEqual([]);expect(parseWatch('{bad')).toBeNull();expect(parseWatch('["A","A",4]')).toEqual(['A'])})
test('region and focus do not substitute a global stock in Tunisia',()=>{const a=sample('AAPL'),fx=sample('USD/TND','Tunisia','FX','TND');const local=[a,fx].filter(s=>inRegion(s,'Tunisia'));expect(focusedSeries(local,instrumentKey(a))).toEqual(fx);expect(focusedSeries([],null)).toBeUndefined()})
test('precision preserves currency rates and TND stock decimals',()=>{expect(quoteDigits(sample('USD/TND','Tunisia','FX','TND'))).toBe(5);expect(quoteDigits(sample('BIAT','Tunisia','Equity','TND'))).toBe(3)})
test('sector returns exclude older dates and keep price bases separate',()=>{const a=sample('A',undefined,undefined,undefined,110),b=sample('B',undefined,undefined,undefined,90),c=sample('C',undefined,undefined,undefined,150,'2026-12-03'),d={...sample('D'),priceBasis:'Adjusted'};const groups=sectorPerformance([a,b,c,d]);expect(groups).toHaveLength(2);expect(groups.find(g=>g.basis==='Unadjusted')?.count).toBe(2);expect(groups.find(g=>g.basis==='Unadjusted')?.change).toBeCloseTo(0)})

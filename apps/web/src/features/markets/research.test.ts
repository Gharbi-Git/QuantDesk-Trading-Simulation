import {test,expect} from 'vitest'
import {screen,research,optionProfit} from './research'
import type {Series} from './marketData'
const sample=(symbol:string,close:number,volume:number|null):Series=>({exchange:'TEST',symbol,name:symbol,region:'Tunisia',kind:'Equity',currency:'TND',sector:'Banking',source:'test',sourceUrl:'https://example.org',priceBasis:'Unadjusted',bars:[{date:'2026-01-01',open:100,high:100,low:100,close:100,volume:1},{date:'2026-01-02',open:close,high:close,low:close,close,volume}]})
test('screener keeps missing volumes last for both directions',()=>{const a=sample('A',101,null),b=sample('B',99,5),c=sample('C',102,1);expect(screen([a,b,c],'','','','volume',true).map(s=>s.symbol)).toEqual(['B','C','A']);expect(screen([a,b,c],'','','','volume',false).map(s=>s.symbol)).toEqual(['C','B','A'])})
test('screener applies exchange sector and text',()=>expect(screen([sample('A',100,1)],'bank','TEST','Banking','symbol',false)).toHaveLength(1))
test('observed-window statistics do not invent volatility or SMA',()=>{const r=research(sample('A',110,1).bars);expect(r.change).toBeCloseTo(10);expect(r.volatility).toBeNull();expect(r.sma).toBeNull()})
test('payoff handles both rights and invalid inputs',()=>{expect(optionProfit('Call',100,3,100,110)).toBe(700);expect(optionProfit('Put',100,3,100,110)).toBe(-300);expect(optionProfit('Put',100,3,100,90)).toBe(700);expect(optionProfit('Call',100,3,0,110)).toBeNull()})

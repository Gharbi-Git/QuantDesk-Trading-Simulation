import {test,expect} from 'vitest'
import {combine,movers,performance} from './marketData'
import type {Series,Feed} from './marketData'
const sample=(symbol:string,close:number,date='2026-12-04'):Series=>({symbol,exchange:'TEST',name:symbol,region:'Tunisia',kind:'Equity',currency:'TND',sector:null,source:'test',sourceUrl:'https://example.org',priceBasis:'Unadjusted',bars:[{date:'2026-12-01',open:100,high:100,low:100,close:100,volume:null},{date,open:close,high:close,low:close,close,volume:12}]})
test('return uses two recorded observations',()=>expect(performance(sample('A',110)).change).toBeCloseTo(10))
test('one observation has no prior close',()=>{const s=sample('A',110);s.bars=s.bars.slice(1);expect(performance(s).change).toBeNull()})
test('movers exclude older dates in the same exchange and rank only equities',()=>{const a=sample('A',110),b=sample('B',90),c=sample('C',140,'2026-12-03'),d={...sample('D',200),kind:'Index'};const result=movers([a,b,c,d]);expect(result.gainers.map(x=>x.s.symbol)).toEqual(['A']);expect(result.losers.map(x=>x.s.symbol)).toEqual(['B'])})
test('missing volume does not become a zero-volume ranking',()=>{const s=sample('A',110);s.bars[1].volume=null;expect(movers([s]).active).toEqual([])})
test('combining feeds retains one coherent latest series',()=>{const f=(s:Series):Feed=>({key:s.symbol,status:'Ready',lastAttemptUtc:null,lastSuccessUtc:null,data:{series:[s],news:[],options:[]}});const a=sample('A',110),b=sample('A',120,'2026-12-03');expect(combine([f(a),f(b)]).series).toEqual([a])})

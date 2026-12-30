import {test,expect} from 'vitest'
import {findInstruments,filterNews} from './workspaceModel'
import type {Series,Article} from './marketData'
const s=(symbol:string,name:string,region='Worldwide'):Series=>({symbol,name,region,exchange:region==='Tunisia'?'BVMT':'NASDAQ',kind:'Equity',currency:'USD',sector:'Technology',source:'test',sourceUrl:'https://example.org',priceBasis:'Unadjusted',bars:[]})
const a=(url:string,region='Worldwide',timestamp='2026-12-10T10:00:00Z'):Article=>({title:'Économie',publisher:'Test',url,region,timestamp,timeKind:'Published',language:'fr',source:'test'})
test('search spans regions and ranks exact symbol first',()=>{expect(findInstruments([s('AA','AAPL test'),s('AAPL','Apple')],'aapl').map(x=>x.symbol)).toEqual(['AAPL','AA']);expect(findInstruments([s('BIAT','Banque','Tunisia')],'tunisia banque')).toHaveLength(1)})
test('search ignores accents and empty searches',()=>{expect(findInstruments([s('T','Société')],'societe')).toHaveLength(1);expect(findInstruments([s('T','Test')],' ')).toEqual([])})
test('news scope, ordering, dedupe and URL safety',()=>{const rows=[a('https://example.org/a'),a('https://example.org/a','Tunisia','2026-12-11T10:00:00Z'),a('javascript:alert(1)','Tunisia'),a('https://example.org/b','Tunisia','bad')];expect(filterNews(rows,'All','economie')).toEqual([rows[1]]);expect(filterNews(rows,'Worldwide','')).toEqual([rows[0]]);expect(filterNews(rows,'Tunisia','not found')).toEqual([])})

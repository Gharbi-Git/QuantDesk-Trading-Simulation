import { test, expect } from 'vitest'
import { accountOrderPreview, prepareExitDraft } from '../api/reliability'
import type { ArenaMarket, ArenaPortfolio, TradingCommand } from '../api/tradingView'
const id='11111111-1111-4111-8111-111111111111'
const market:ArenaMarket={instrumentId:'AAPL',step:1,referencePrice:100,plannedAtUtc:'2026-12-03T12:00:00Z',book:{sequence:1,bids:[{price:99.95,quantity:20}],asks:[{price:100.05,quantity:20}]}}
const position=(quantity:number,availableShares=quantity)=>({instrumentId:'AAPL',quantity,availableShares,reservedShares:quantity-availableShares})
const portfolio=(quantity:number,availableShares=quantity,availableCash=10000):ArenaPortfolio=>({accountId:id,currency:'USD',cashBalance:10000,availableCash,reservedCash:10000-availableCash,realizedPnl:0,nav:null,positions:[position(quantity,availableShares)]})
const sell:TradingCommand={kind:'submit',orderId:id,side:'Sell',quantity:10,limitPrice:99.95}
const buy:TradingCommand={...sell,side:'Buy',limitPrice:100.05}
const gate={active:true,readOnly:false,busy:false,pending:false,stale:false,canSubmit:true}
test('liquidity does not imply account eligibility for an empty position',()=>{
 const p=accountOrderPreview(sell,market,portfolio(0))!
 expect(p.executable).toBe(10);expect(p.eligible).toBe(0);expect(p.mayRest).toBe(0);expect(p.problem).toContain('Insufficient available shares')
})
test('over-reserved sell is blocked in full rather than pretending to execute five shares',()=>{
 const p=accountOrderPreview(sell,market,portfolio(10,5))!
 expect(p.eligible).toBe(0);expect(p.mayRest).toBe(0)
})
test('buying power must cover full limit notional even when displayed liquidity is cheaper',()=>{
 const p=accountOrderPreview({...buy,limitPrice:101},market,portfolio(0,0,1005))!
 expect(p.executable).toBe(10);expect(p.eligible).toBe(0);expect(p.problem).toBe('Insufficient available cash.')
})
test('funded orders preview partial execution and resting remainder',()=>{
 const p=accountOrderPreview({...buy,quantity:25},market,portfolio(0))!
 expect(p.eligible).toBe(20);expect(p.mayRest).toBe(5);expect(p.problem).toBeNull()
 const resting=accountOrderPreview({...buy,limitPrice:90},market,portfolio(0))!
 expect(resting.eligible).toBe(0);expect(resting.mayRest).toBe(10);expect(resting.problem).toBeNull()
})
test('exit drafts use available shares and current bid, never reserved shares',()=>{
 expect(prepareExitDraft(position(10),market,gate)).toEqual({reason:null,draft:{side:'Sell',quantity:'10',price:'99.95'}})
 expect(prepareExitDraft(position(10,5),market,gate).draft?.quantity).toBe('5')
 expect(prepareExitDraft(position(100001),market,gate).draft?.quantity).toBe('100000')
})
test('exit disabled states explain zero ownership, reserved shares and unavailable bid',()=>{
 expect(prepareExitDraft(position(0),market,gate).reason).toBe('No open position to exit.')
 expect(prepareExitDraft(position(10,0),market,gate).reason).toContain('reservations')
 expect(prepareExitDraft(position(10),{...market,book:null},gate).reason).toContain('No current bid')
 expect(prepareExitDraft(position(10),{...market,instrumentId:'MSFT'},gate).draft).toBeNull()
})
test('exit is fenced during mutation, uncertain command, stale data, unsupported browser or inactive view',()=>{
 for(const blocked of [{busy:true},{pending:true},{stale:true},{canSubmit:false},{active:false},{readOnly:true}]){
   const result=prepareExitDraft(position(10),market,{...gate,...blocked});expect(result.draft).toBeNull();expect(result.reason).toBeTruthy()
 }
})

import { test, expect } from 'vitest'
import { ArenaHttpError } from '../api/lobbyApi'
import { sendWithBusyRetry, orderPreview, orderStatus, contactStatus, formatReturn } from '../api/reliability'
import { sendCommand } from '../api/tradingView'
import type { ArenaMarket, ArenaOrder, TradingCommand, TradingDecision } from '../api/tradingView'
const id='11111111-1111-4111-8111-111111111111',match='22222222-2222-4222-8222-222222222222'
const order={kind:'submit' as const,orderId:id,side:'Buy' as const,quantity:25,limitPrice:100.57}
const decision:TradingDecision={orderId:id,commandId:id,decision:'Accepted',reconciled:true}
const busy=()=>new ArenaHttpError(409,'Market refreshing','market_busy_before_admission')
const signal=()=>new AbortController().signal
const market:ArenaMarket={instrumentId:'AAPL',step:1,referencePrice:100.5,plannedAtUtc:'2026-12-03T12:00:00Z',book:{sequence:1,bids:[{price:100.45,quantity:20},{price:100.43,quantity:20}],asks:[{price:100.55,quantity:20},{price:100.57,quantity:20}]}}
test('explicit lock timeouts retry identical order payload and identity, at most three attempts',async()=>{
 const seen:TradingCommand[]=[];const result=await sendWithBusyRetry(match,order,signal(),async(_,c)=>{seen.push(c);if(seen.length<3)throw busy();return decision},async()=>{})
 expect(seen).toEqual([order,order,order]);expect(result).toEqual(decision)
 let count=0;await expect(sendWithBusyRetry(match,order,signal(),async()=>{count++;throw busy()},async()=>{})).rejects.toThrow('Market refreshing');expect(count).toBe(3)
})
test('generic conflicts and uncertain transport outcomes are never automatically retransmitted',async()=>{
 for(const e of [new ArenaHttpError(409,'conflict'),new ArenaHttpError(503,'unknown'),new TypeError('network')]){let count=0;await expect(sendWithBusyRetry(match,order,signal(),async()=>{count++;throw e},async()=>{})).rejects.toThrow(e.message);expect(count).toBe(1)}
})
test('abort fences retry before another transmission',async()=>{
 const c=new AbortController();let count=0;await expect(sendWithBusyRetry(match,order,c.signal,async()=>{count++;throw busy()},async()=>{c.abort(new Error('left match'))})).rejects.toThrow('left match');expect(count).toBe(1)
})
test('server machine code is preserved from HTTP error',async()=>{
 const response=(x:unknown,status:number)=>new Response(JSON.stringify(x),{status})
 try {await sendCommand(match,order,signal(),async u=>String(u).endsWith('/csrf')?response({csrfToken:'token'},200):response({error:'Market refreshing',code:'market_busy_before_admission'},409));throw new Error('expected rejection')}catch(e){expect(e instanceof ArenaHttpError&&e.code).toBe('market_busy_before_admission')}
})
test('order guidance reflects compatible depth, partial fills and remote limits',()=>{
 const p=orderPreview(order,market)!;expect(p.executable).toBe(25);expect(p.remaining).toBe(0);expect(p.notional.toFixed(2)).toBe('2513.85');expect(orderPreview({...order,limitPrice:100.55},market)?.remaining).toBe(5);expect(orderPreview({...order,limitPrice:10},market)?.executable).toBe(0);expect(orderPreview({...order,limitPrice:10},market)?.far).toBe(true);expect(orderPreview({...order,side:'Sell',limitPrice:100.45},market)?.executable).toBe(20);expect(orderPreview(order,{...market,book:null})).toBeNull()
})
test('status distinguishes unsettled submission, partial fill, cancellation and release',()=>{
 const row:ArenaOrder={orderId:id,instrumentId:'AAPL',side:'Buy',quantity:25,limitPrice:100.57,filledQuantity:5,remainingQuantity:20,reservationStatus:'Active',submissionState:'Accepted',submissionReconciled:true}
 expect(orderStatus(row)).toBe('Partially filled');expect(orderStatus({...row,submissionReconciled:false})).toBe('Confirming submission');expect(orderStatus({...row,reservationStatus:'Released',cancellationReconciled:true,cancellationState:'Accepted'})).toBe('Cancelled');expect(orderStatus({...row,reservationStatus:'Released'})).toBe('Released');expect(orderStatus({...row,reservationStatus:'Filled'})).toBe('Filled')
})
test('contact is advisory and short-match returns preserve precision',()=>{
 expect(contactStatus(null,market.plannedAtUtc)).toBe('Opponent contact unknown');expect(contactStatus('2026-12-03T11:59:55Z',market.plannedAtUtc)).toBe('Opponent recently active');expect(contactStatus('2026-12-03T11:59:40Z',market.plannedAtUtc)).toBe('Opponent contact delayed');expect(formatReturn(-.00003)).toBe('-0.0030%');expect(formatReturn(.00005)).toBe('0.0050%');expect(formatReturn(-1e-10)).toBe('0.0000%')
})

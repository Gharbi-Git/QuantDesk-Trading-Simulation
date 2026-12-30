import { test, expect } from 'vitest'
import { commandKey, loadCommand, sendCommand, validCommand, readResult, orderProblem, confirmedCommand, readTradingView } from '../api/tradingView'
const id = '11111111-1111-4111-8111-111111111111', match='22222222-2222-4222-8222-222222222222', cancel='33333333-3333-4333-8333-333333333333'
const order = {kind:'submit' as const,orderId:id,side:'Buy' as const,quantity:2,limitPrice:100.25}
const signal = () => new AbortController().signal
const response = (data:unknown,status=200) => new Response(JSON.stringify(data),{status,headers:{'content-type':'application/json'}})
test('limit order validation and isolated persisted command',()=>{
  expect(validCommand(order)).toBe(true)
  expect(validCommand({...order,limitPrice:100.00001})).toBe(false)
  expect(validCommand({...order,quantity:1.5})).toBe(false)
  const key=commandKey(match,id)
  expect(loadCommand({getItem:k=>k===key?JSON.stringify(order):null},key)).toEqual(order)
  expect(loadCommand({getItem:k=>k===key?JSON.stringify(order):null},commandKey(match,cancel))).toBeNull()
})
test('order submission and retry preserve command identity and CSRF',async()=>{
  const bodies:unknown[]=[]
  const fetcher:typeof fetch=async(url,init)=>{if(String(url).endsWith('/csrf'))return response({csrfToken:'token'});bodies.push(JSON.parse(String(init?.body)));expect(new Headers(init?.headers).get('X-CSRF-TOKEN')).toBe('token');return response({orderId:id,commandId:id,decision:'Accepted',reconciled:true})}
  await sendCommand(match,order,signal(),fetcher);await sendCommand(match,order,signal(),fetcher)
  expect(bodies).toEqual([{orderId:id,side:'Buy',quantity:2,limitPrice:100.25},{orderId:id,side:'Buy',quantity:2,limitPrice:100.25}])
})
test('cancel preserves distinct stable command ID',async()=>{
  const fetcher:typeof fetch=async(url,init)=>{if(String(url).endsWith('/csrf'))return response({csrfToken:'token'});expect(String(url)).toBe(`/api/arena/matches/${match}/orders/${id}/cancel`);expect(JSON.parse(String(init?.body))).toEqual({commandId:cancel});return response({orderId:id,commandId:cancel,decision:'Accepted',reconciled:false})}
  expect((await sendCommand(match,{kind:'cancel',orderId:id,commandId:cancel},signal(),fetcher)).reconciled).toBe(false)
})
test('mismatched native response cannot confirm a command',async()=>{
  const fetcher:typeof fetch=async(url)=>String(url).endsWith('/csrf')?response({csrfToken:'token'}):response({orderId:cancel,commandId:cancel,decision:'Accepted',reconciled:true})
  await expect(sendCommand(match,order,signal(),fetcher)).rejects.toThrow('Unverified exchange response')
})
test('result must belong to the requested match',async()=>{
  await expect(readResult(match,signal(),async()=>response({matchId:cancel,outcome:'Win',score:{finalEquity:10000},equity:[]}))).rejects.toThrow('Invalid final result')
})

test('cash and share availability prevents impossible orders',()=>{
 const portfolio={accountId:id,currency:'USD',cashBalance:100,availableCash:100,reservedCash:0,realizedPnl:0,nav:null,positions:[{instrumentId:'AAPL',quantity:3,availableShares:1,reservedShares:2}]}
 expect(orderProblem(order,portfolio,'AAPL')).toBe('Insufficient available cash.')
 expect(orderProblem({...order,side:'Sell'},portfolio,'AAPL')).toBe('Insufficient available shares. Short selling is disabled.')
 expect(orderProblem({...order,side:'Sell',quantity:1},portfolio,'AAPL')).toBeNull()
})
test('saved commands clear only on matching reconciled decisions',()=>{
 const row={orderId:id,instrumentId:'AAPL',side:'Buy',quantity:2,limitPrice:100.25,filledQuantity:0,remainingQuantity:2,reservationStatus:'Active',submissionState:'Accepted',submissionReconciled:true,cancellationCommandId:cancel,cancellationState:'Accepted',cancellationReconciled:true}
 expect(confirmedCommand(order,[{...row,submissionReconciled:false}])).toBeNull()
 expect(confirmedCommand(order,[{...row,limitPrice:100}])).toBeNull()
 expect(confirmedCommand(order,[row])).toBe('Accepted')
 expect(confirmedCommand({kind:'cancel',orderId:id,commandId:cancel},[{...row,cancellationReconciled:false}])).toBeNull()
 expect(confirmedCommand({kind:'cancel',orderId:id,commandId:cancel},[row])).toBe('Accepted')
})
test('structured HTTP conflict explains the trading problem',async()=>{
 const fetcher:typeof fetch=async(url)=>String(url).endsWith('/csrf')?response({csrfToken:'token'}):response({error:'Insufficient available cash.'},409)
 await expect(sendCommand(match,order,signal(),fetcher)).rejects.toThrow('Insufficient available cash.')
})

test('no initial market snapshot is an ordinary empty response',async()=>{
 const p={accountId:id,currency:'USD',cashBalance:100,availableCash:100,reservedCash:0,realizedPnl:0,nav:null,positions:[]}
 const f:typeof fetch=async url=>String(url).endsWith('/market')?new Response(null,{status:204}):response(String(url).endsWith('/portfolio')?p:[])
 expect((await readTradingView(match,id,signal(),f)).market).toBeNull()
})

import {test,expect} from 'vitest'
import {appendBookSample, contiguousObservations, distribution, executionQuality, liquidity, pearson, rollingStatistics, rollingTradeVwap, sampleDeviation, simulateDepth, statistics, validBook} from '../api/quantIntelligence'
import type {Book,Observation} from '../api/quantIntelligence'
import type {Activity,Print} from '../api/workstation'
const utc=(t:number)=>new Date(t).toISOString()
const points=(prices:number[],start=0):Observation[]=>prices.map((price,i)=>({price,step:start+i,atUtc:utc((start+i)*1000)}))
const book:Book={sequence:7,bids:[{price:99,quantity:30},{price:98,quantity:80}],asks:[{price:101,quantity:10},{price:102,quantity:40}]}
const print=(sequence:number,at:number,price:number,quantity:number,yourSide:Print['yourSide']=null,yourOrderId:string|null=null):Print=>({sequence,atUtc:utc(at),price,quantity,yourSide,yourOrderId})
const activity:Activity={matchId:'match',startsAtUtc:utc(0),endsAtUtc:utc(10000),completed:false,checkpoint:12,
  orders:[{orderId:'buy',admittedAtUtc:utc(1000),side:'Buy',quantity:10,limitPrice:102,filledQuantity:5,status:'Active',decision:'Accepted',cancellationDecision:null},{orderId:'sell',admittedAtUtc:utc(2000),side:'Sell',quantity:5,limitPrice:99,filledQuantity:5,status:'Filled',decision:'Accepted',cancellationDecision:null},{orderId:'rejected',admittedAtUtc:utc(2000),side:'Buy',quantity:99,limitPrice:100,filledQuantity:0,status:'Released',decision:'Rejected',cancellationDecision:null}],
  prints:[print(1,2000,100,2,'Buy','buy'),print(2,3000,101,3,'Buy','buy'),print(3,4000,101,5,'Sell','sell'),print(4,5000,100,100)]}
test('log returns, sample volatility, ROC and realized variance have known numerical values',()=>{
  const s=statistics(points([100,100*Math.exp(.01),100*Math.exp(.03),100*Math.exp(.02)]),3)
  expect(s.returns[0]).toBeCloseTo(.01,12);expect(s.returns[1]).toBeCloseTo(.02,12);expect(s.latestReturn).toBeCloseTo(-.01,12)
  expect(s.volatility).toBeCloseTo(Math.sqrt((.01**2+.02**2+.01**2-(.02**2/3))/2),12)
  expect(s.rateOfChange).toBeCloseTo(Math.exp(.02)-1,12);expect(s.realizedVariance).toBeCloseTo(.0006,12)
})
test('price Z-score uses last n prices and sample deviation',()=>{expect(statistics(points([1,2,3]),3).zScore).toBe(1);expect(sampleDeviation([1,2,3])).toBe(1)})
test('insufficient and flat observations never manufacture moments',()=>{
  const warm=statistics(points([100,101]),20),flat=statistics(points(Array(21).fill(100)),20)
  expect(warm.windowReady).toBe(false);expect(warm.volatility).toBeNull();expect(warm.realizedVariance).toBeNull();expect(warm.zScore).toBeNull()
  expect(flat.volatility).toBe(0);expect(flat.zScore).toBeNull();expect(flat.skewness).toBeNull();expect(flat.excessKurtosis).toBeNull();expect(flat.autocorrelation).toBeNull()
})
test('missing market step restarts the contiguous window, invalid price resets it',()=>{
  const p=[...points([1,2]),...points([4,5],3)];expect(contiguousObservations(p).map(x=>x.step)).toEqual([3,4]);expect(statistics(p,2).volatility).toBeNull()
  expect(contiguousObservations([...points([1,2]),{step:2,price:0,atUtc:utc(2000)},...points([5],3)]).map(x=>x.step)).toEqual([3])
})
test('duplicate steps and non-increasing time cannot bridge a return',()=>{
  expect(contiguousObservations([{step:0,price:100,atUtc:utc(0)},{step:1,price:101,atUtc:utc(0)}]).length).toBe(1)
  expect(contiguousObservations([...points([1,2]),...points([3,4],1)]).map(x=>x.price)).toEqual([3,4])
})
test('descriptive moments and lag-one autocorrelation for alternating returns',()=>{
  let price=100;const prices=[price];for(let i=0;i<20;i++){price*=Math.exp(i%2?.01:-.01);prices.push(price)}
  const s=statistics(points(prices),20);expect(s.skewness).toBeCloseTo(0,10);expect(s.excessKurtosis).toBeCloseTo(-2,10);expect(s.autocorrelation).toBeCloseTo(-1,10)
  expect(pearson([1,1,1],[1,2,3])).toBeNull();expect(pearson([1,2],[1,2])).toBeNull()
})
test('histogram conserves counts including rightmost boundary and constant observations',()=>{
  expect(distribution([-1,0,1],2).map(b=>b.count)).toEqual([1,2]);expect(distribution([0,0])).toEqual([{lo:0,hi:0,count:2}]);expect(distribution([NaN])).toEqual([])
})
test('rolling analytics never use a future observation',()=>{
  const a=points([100,102,103,107,90]),r=rollingStatistics(a,2)
  expect(r[1].volatility).toBeNull();expect(r[2].volatility).toBeCloseTo(statistics(a.slice(0,3),2).volatility!,12);expect(r[2].zScore).toBeCloseTo(statistics(a.slice(0,3),2).zScore!,12)
})
test('microprice uses opposite price weighting, depth imbalance uses all displayed levels',()=>{
  const d=liquidity(book)!;expect(d.mid).toBe(100);expect(d.microprice).toBe(100.5);expect(d.spreadBps).toBe(200);expect(d.imbalance).toBe(.375)
})
test('one-sided and empty books preserve unavailable midpoint, reject crossed and unordered books',()=>{
  expect(liquidity({...book,asks:[]})!.mid).toBeNull();expect(liquidity({...book,asks:[],bids:[]})!.imbalance).toBeNull()
  expect(validBook({...book,asks:[{price:98,quantity:1}]})).toBe(false);expect(validBook({...book,bids:[...book.bids].reverse()})).toBe(false)
  expect(validBook({...book,asks:[{price:101,quantity:0}]})).toBe(false)
})
test('buy book walk estimates VWAP, partial depth and midpoint cost',()=>{
  const x=simulateDepth(book,'Buy',60,null)!;expect(x.filled).toBe(50);expect(x.remaining).toBe(10);expect(x.average).toBeCloseTo(101.8);expect(x.notional).toBe(5090);expect(x.depthConsumed).toBe(1);expect(x.slippageBps).toBeCloseTo(.8/101*10000);expect(x.midpointCostBps).toBeCloseTo(180)
})
test('sell book walk consumes bids in descending order with adverse cost sign',()=>{
  const x=simulateDepth(book,'Sell',50,null)!;expect(x.fills.map(f=>f.fill)).toEqual([30,20]);expect(x.average).toBeCloseTo(98.6);expect(x.slippageBps).toBeCloseTo(.4/99*10000)
})
test('price constraint, no fill, invalid quantity and insufficient depth',()=>{
  expect(simulateDepth(book,'Buy',20,101)!.filled).toBe(10);expect(simulateDepth(book,'Sell',50,99)!.filled).toBe(30)
  const no=simulateDepth(book,'Buy',20,100)!;expect(no.average).toBeNull();expect(no.slippageBps).toBeNull();expect(no.fillRatio).toBe(0)
  expect(simulateDepth(book,'Buy',1.5,null)).toBeNull();expect(simulateDepth(book,'Buy',1,0)).toBeNull()
})
test('book samples retain distinct poll receipts, deduplicate same receipt, bound history and reset on rollback',()=>{
  let s=appendBookSample([],book,1);s=appendBookSample(s,book,1);expect(s.length).toBe(1)
  for(let i=2;i<=125;i++)s=appendBookSample(s,book,i)
  expect(s.length).toBe(120);expect(s[0].receivedAt).toBe(6)
  expect(appendBookSample(s,{...book,sequence:6},126).length).toBe(1)
})
test('settled VWAP honors exact window and ignores future prints',()=>{
  const tape=[print(1,1000,10,99),print(2,2000,100,2),print(3,3000,103,1),print(4,4000,999,99)]
  expect(rollingTradeVwap(tape,utc(1000),utc(3000))).toEqual({vwap:101,quantity:3});expect(rollingTradeVwap([],utc(0),utc(10))).toBeNull()
  expect(rollingTradeVwap([tape[1],tape[1]],utc(0),utc(3000))).toBeNull()
})
test('actual own-fill metrics exclude anonymous prints and rejected orders',()=>{
  const q=executionQuality(activity)!;expect(q.acceptedOrders).toBe(2);expect(q.ownPrints).toBe(3);expect(q.filledShares).toBe(10);expect(q.fillRatio).toBeCloseTo(2/3);expect(q.limitImprovementUsd).toBe(17);expect(q.limitImprovementBps).toBeCloseTo(17/1005*10000);expect(q.weightedAdmissionToFillMs).toBe(1800);expect(q.meanFirstFillMs).toBe(1500)
})
test('execution metrics refuse unknown, mismatched, pre-admission, duplicate, overfilled and limit-violating prints',()=>{
  for(const bad of [print(5,5000,100,1,'Buy','foreign'),print(5,5000,100,1,'Sell','buy'),print(5,500,100,1,'Buy','buy'),activity.prints[0],print(5,5000,100,6,'Buy','buy'),print(5,5000,103,1,'Buy','buy')])expect(executionQuality({...activity,prints:[...activity.prints,bad]})).toBeNull()
})
test('no accepted orders or no fills are not fabricated zero latency or improvement',()=>{
  const no=executionQuality({...activity,orders:[],prints:[]})!;expect(no.fillRatio).toBeNull();expect(no.weightedAdmissionToFillMs).toBeNull();expect(no.limitImprovementBps).toBeNull()
  expect(executionQuality({...activity,prints:[]})!.fillRatio).toBe(0)
})

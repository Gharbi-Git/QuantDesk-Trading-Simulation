import {test,expect} from 'vitest'
import {sma,ema,bollinger,rsi,atr,macd,stochastic,executionVwap} from '../api/technicalAnalysis'
import {choosePrivatePreset} from '../api/privateRules'
import {depthStats,indicativePosition,riskReward} from '../api/professional'
import type {Candle,Print} from '../api/workstation'
const bars:Candle[]=[{time:0,open:10,high:12,low:9,close:11,volume:0},{time:5000,open:13,high:14,low:13,close:13,volume:0},{time:10000,open:13,high:15,low:12,close:14,volume:0}]
const presets=[{rulesVersion:'a',tradingSeconds:300,startingCash:10000},{rulesVersion:'b',tradingSeconds:900,startingCash:10000},{rulesVersion:'c',tradingSeconds:900,startingCash:25000}]
test('duration keeps capital and resolves server rule',()=>expect(choosePrivatePreset(presets,presets[0],'tradingSeconds',900)).toEqual(presets[1]))
test('capital retains duration and refuses unapproved value',()=>{expect(choosePrivatePreset(presets,presets[1],'startingCash',25000)).toEqual(presets[2]);expect(choosePrivatePreset(presets,presets[1],'startingCash',999)).toBeUndefined()})
test('SMA warmup and rolling window',()=>expect(sma([1,2,3,4,5],3)).toEqual([null,null,2,3,4]))
test('EMA SMA seeded',()=>expect(ema([1,2,3,5],3)).toEqual([null,null,2,3.5]))
test('Bollinger population deviation and constant price',()=>{expect(bollinger([2,2,2],2).upper).toEqual([null,2,2]);expect(bollinger([1,3],2).upper).toEqual([null,4]);expect(bollinger([1,3],2).lower).toEqual([null,0])})
test('Wilder RSI warmup, trend and flat convention',()=>{expect(rsi([1,2,3],2)).toEqual([null,null,100]);expect(rsi([3,2,1],2)).toEqual([null,null,0]);expect(rsi([2,2,2],2)).toEqual([null,null,50]);expect(rsi([1,2,1],2)).toEqual([null,null,50])})
test('ATR includes price gaps',()=>expect(atr(bars,2)).toEqual([null,3,3]))
test('MACD warmup and constant price',()=>{const x=macd(Array(40).fill(100));expect(x.line[24]).toBeNull();expect(x.line[25]).toBe(0);expect(x.signal[32]).toBeNull();expect(x.signal[33]).toBe(0);expect(x.histogram[39]).toBe(0)})
test('VWAP counts actual weighted prints and excludes future fills',()=>{const prints:Print[]=[{atUtc:new Date(1000).toISOString(),sequence:1,price:10,quantity:1,yourSide:null,yourOrderId:null},{atUtc:new Date(5000).toISOString(),sequence:2,price:12,quantity:3,yourSide:null,yourOrderId:null}];expect(executionVwap(bars,prints,0,5)).toEqual([10,11.5,11.5]);expect(executionVwap(bars,[],0,5)).toEqual([null,null,null])})
test('stochastic uses high and low over window',()=>expect(stochastic(bars,2)).toEqual([null,80,100*(14-12)/(15-12)]))
test('depth reports only displayed liquidity',()=>{const d=depthStats({sequence:1,bids:[{price:99,quantity:3},{price:98,quantity:2}],asks:[{price:101,quantity:5}]});expect(d.bids[1].cumulative).toBe(5);expect(d.imbalance).toBe(0);expect(d.mid).toBe(100);expect(d.spreadBps).toBe(200);expect(depthStats({sequence:2,bids:[],asks:[]}).imbalance).toBeNull()})
test('position values include owned reserved shares and actual basis',()=>{const p={instrumentId:'AAPL',quantity:10,availableShares:5,reservedShares:5,costBasis:1000};const m={instrumentId:'AAPL',step:1,referencePrice:102,plannedAtUtc:new Date(0).toISOString()};expect(indicativePosition(p,m)).toEqual({marketValue:1020,average:100,unrealized:20});expect(indicativePosition({...p,costBasis:undefined},m)).toBeNull()})
test('risk/reward is a hypothetical long position not an order',()=>{expect(riskReward(100,98,106,10)).toEqual({risk:20,reward:60,ratio:3});expect(riskReward(100,101,106,10)).toBeNull()})

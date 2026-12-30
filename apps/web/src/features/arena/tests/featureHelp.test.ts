import {test,expect} from 'vitest'
import {featureHelp} from '../api/featureHelp'
import {depthStats,riskReward} from '../api/professional'
import type {FeatureTopic} from '../api/featureHelp'
test('all workstation educational topics have formulas, examples and limitations',()=>{const required:FeatureTopic[]=['bulkCancel','depth','midpoint','spread','imbalance','riskReward','preview','notional','position','equity','orders','exit','chart','overlay','lower','sma','ema','bands','vwap','rsi','macd','atr','stochastic','levels','rules'];expect(Object.keys(featureHelp).length).toBe(required.length);for(const k of required){for(const value of Object.values(featureHelp[k]))expect(value.length>0).toBe(true)}})
test('screenshot book has 40 shares per side and 9.99 bps',()=>{const d=depthStats({sequence:1,bids:[{price:100.08,quantity:20},{price:100.06,quantity:20}],asks:[{price:100.18,quantity:20},{price:100.20,quantity:20}]});expect(d.mid?.toFixed(2)).toBe('100.13');expect(d.spreadBps?.toFixed(2)).toBe('9.99');expect(d.imbalance).toBe(0);expect(d.bids.at(-1)?.cumulative).toBe(40)})
test('empty and one-sided depth do not invent a midpoint',()=>{const d=depthStats({sequence:1,bids:[],asks:[{price:100,quantity:20}]});expect(d.mid).toBeNull();expect(d.spreadBps).toBeNull();expect(d.imbalance).toBe(-1);expect(depthStats({sequence:1,bids:[],asks:[]}).imbalance).toBeNull()})
test('educational risk reward example matches calculation',()=>{expect(riskReward(100,99.5,101,40)).toEqual({risk:20,reward:40,ratio:2});expect(riskReward(100,100,101,40)).toBeNull()})

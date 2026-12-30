import {describe,it,expect} from 'vitest'
import {aggregateCandles,bucketTrades,executionVwap,viewport} from './simulationChartModel'
const bars=[{step:0,open:100,high:102,low:99,close:101,volume:4},{step:2,open:101,high:103,low:100,close:102,volume:6},{step:12,open:98,high:98,low:98,close:98,volume:2}]
describe('simulation chart data',()=>{
 it('uses first/last real executions, high/low and total volume',()=>{expect(aggregateCandles(bars,5)).toEqual([{step:0,open:100,high:103,low:99,close:102,volume:10},{step:10,open:98,high:98,low:98,close:98,volume:2}])})
 it('does not fill missing intervals, accepts unsorted input without mutating it',()=>{expect(aggregateCandles([...bars].reverse(),1)).toEqual(bars);expect(aggregateCandles([],5)).toEqual([]);expect(()=>aggregateCandles(bars,0)).toThrow()})
 it('bounds zoom and navigation at the simulation limits',()=>{expect(viewport(20,5,0)).toEqual({start:16,end:20});expect(viewport(20,5,4)).toEqual({start:12,end:16});expect(viewport(20,5,100)).toEqual({start:0,end:0})})
 it('filters exact interval and orders by execution sequence',()=>{const tape=[{sequence:3,step:5,price:110,quantity:1},{sequence:2,step:4,price:102,quantity:3},{sequence:1,step:0,price:100,quantity:1}];expect(bucketTrades(tape,2,5).map(t=>t.sequence)).toEqual([1,2]);expect(executionVwap(tape)).toBeCloseTo(103.2);expect(executionVwap([])).toBeNull()})
})

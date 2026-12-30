import {describe,it,expect} from 'vitest'
import {wheelTarget,wheelIndex,remainingSeconds} from './historicalAtlasModel'
import {eventCatalog} from './timeMachineCatalog'
describe('Financial Atlas',()=>{
 it('has ten unique events, thirty assignments and valid video ids',()=>{expect(new Set(eventCatalog.map(e=>e.id)).size).toBe(10);expect(eventCatalog.reduce((n,e)=>n+e.missions.length,0)).toBe(30);for(const e of eventCatalog){expect(e.video).toMatch(/^[A-Za-z0-9_-]{11}$/);expect(new Set(e.missions.map(m=>m.title)).size).toBe(3);expect(e.chart.points.every(p=>Number.isFinite(p.value))).toBe(true)}})
 it('lands the selected sector for every event across repeated spins',()=>{let previous=0;for(let pass=0;pass<20;pass++)for(let i=0;i<eventCatalog.length;i++){const target=wheelTarget(previous,i,eventCatalog.length);expect(wheelIndex(target,eventCatalog.length)).toBe(i);expect(target).toBeGreaterThan(previous);previous=target}})
 it('counts down from an absolute persisted deadline',()=>{const deadline='2026-12-09T12:10:00Z',start=Date.parse('2026-12-09T12:00:00Z');expect(remainingSeconds(deadline,start)).toBe(600);expect(remainingSeconds(deadline,start+599001)).toBe(1);expect(remainingSeconds(deadline,start+600000)).toBe(0);expect(remainingSeconds(deadline,start+900000)).toBe(0);expect(remainingSeconds(null,start)).toBeNull()})
})

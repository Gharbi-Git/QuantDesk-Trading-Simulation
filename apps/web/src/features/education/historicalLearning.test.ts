import {describe,it,expect} from 'vitest'
import {eventCatalog} from './timeMachineCatalog'
import {learning,terms} from './historicalLearning'
import {chronology} from './historicalChronology'
describe('Historical learning content',()=>{
 it('explains every impact metric and every glossary term for all ten events',()=>{
  expect(eventCatalog.length).toBe(10)
  for(const e of eventCatalog){const detail=learning[e.id];expect(detail.metrics.length).toBe(e.metrics.length);expect(detail.terms.length).toBeGreaterThanOrEqual(5);expect(detail.example.length).toBeGreaterThan(50);for(const t of detail.terms)expect(terms[t].length).toBeGreaterThan(25)}
 })
})

describe('Editorial historical timeline',()=>{
 it('has one detailed milestone per original timeline point in every event',()=>{
  expect(Object.keys(chronology).sort()).toEqual(eventCatalog.map(e=>e.id).sort())
  for(const e of eventCatalog){const points=chronology[e.id];expect(points.length).toBe(e.timeline.length);expect(new Set(points.map(p=>p.date)).size).toBe(points.length);for(const p of points){expect(p.date.length).toBeGreaterThan(0);expect(p.title.length).toBeGreaterThan(0);expect(p.detail.length).toBeGreaterThan(60);expect(p.lesson.length).toBeGreaterThan(25)}}
 })
})

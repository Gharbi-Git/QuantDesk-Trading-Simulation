import {test,expect} from 'vitest'
import {requiresRejoin,forfeitResultTitle} from '../api/rejoin'
import type {ArenaMatch} from '../types/lobby'
const match=(state:ArenaMatch['state'])=>({state} as ArenaMatch)
test('returning to running match needs explicit rejoin',()=>expect(requiresRejoin(match('Running'),'unresolved',false)).toBe(true))
test('ordinary match start never shows recovery modal',()=>expect(requiresRejoin(match('Running'),'entered',false)).toBe(false))
test('read only monitor never shows recovery modal',()=>expect(requiresRejoin(match('Running'),'unresolved',true)).toBe(false))
test('terminal and unfunded matches do not show recovery modal',()=>{expect(requiresRejoin(match('Completed'),'unresolved',false)).toBe(false);expect(requiresRejoin(match('Waiting'),'unresolved',false)).toBe(false)})
test('forfeiture label is distinct from financial performance',()=>{expect(forfeitResultTitle('Win',{reason:'Abandonment',youForfeited:false})).toBe('Victory by forfeiture');expect(forfeitResultTitle('Loss',{reason:'Surrender',youForfeited:true})).toBe('Defeat by forfeiture');expect(forfeitResultTitle('Win')).toBe('Victory')})

test('forfeited and finalizing sessions cannot be resumed for trading',()=>{expect(requiresRejoin({...match('Running'),forfeiture:{reason:'Surrender',youForfeited:true,decidedAtUtc:'2026-12-03T10:00:00Z'}},'unresolved',false)).toBe(false);expect(requiresRejoin(match('Finalizing'),'unresolved',false)).toBe(false)})

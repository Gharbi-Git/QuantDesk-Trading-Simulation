import { test, expect } from 'vitest'
import { contactNotice } from '../api/contact'
import type { ArenaOpponentContact } from '../types/lobby'
const now='2026-12-03T10:00:00Z'
const contact:ArenaOpponentContact={status:'Interrupted',lastContactUtc:'2026-12-03T09:59:50Z',graceEndsAtUtc:'2026-12-03T10:00:18Z',reconnectedAtUtc:null}
test('interruption uses server grace deadline rather than client clock',()=>{
 const n=contactNotice(contact,now,false);expect(n.title).toBe('Opponent connection interrupted');expect(n.detail).toContain('18s remaining')
})
test('elapsed grace never claims a forfeit',()=>{
 const n=contactNotice({...contact,status:'Absent'},now,false);expect(n.title).toBe('Opponent has not returned');expect(n.detail).toContain('abandonment decision is eligible')
})
test('reconnection has explicit notification',()=>{
 expect(contactNotice({...contact,status:'Reconnected'},now,false).title).toBe('Opponent reconnected')
})
test('stale local connection cannot assert remote absence',()=>{
 expect(contactNotice({...contact,status:'Absent'},now,true).title).toBe('Opponent status unavailable')
})
test('missing or inconsistent status is unknown',()=>{
 expect(contactNotice(null,now,false).title).toBe('Opponent contact unknown');expect(contactNotice({...contact,graceEndsAtUtc:null},now,false).title).toBe('Opponent contact unknown');expect(contactNotice(contact,undefined,false).title).toBe('Opponent contact unknown')
})

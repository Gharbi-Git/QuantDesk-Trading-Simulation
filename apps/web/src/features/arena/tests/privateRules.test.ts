import { test,expect } from 'vitest'
import { invitation, parseInvitation, privatePresets, matchRulesAgree } from '../api/privateRules'
import { readLobby, createLobbyApi } from '../api/lobbyApi'
import type { ArenaRules, ArenaMatch } from '../types/lobby'
const id='10000000-0000-4000-8000-000000000001', mid='20000000-0000-4000-8000-000000000002', code='30000000-0000-4000-8000-000000000003'
const custom={rulesVersion:'arena-pvp-private-v1-15m-25000',startingCash:25000,tradingSeconds:900}
const base={rulesVersion:'arena-pvp-local-v1',startingCash:10000,tradingSeconds:300}
const rules:ArenaRules={...base, mode:'PvP',currency:'USD',warmupSeconds:5,countdownSeconds:5,funding:'IndependentVirtualCapital',readinessEnabled:false,tradingEnabled:true,roomEnabled:true,privateRoomsEnabled:true,privatePresets:[base,custom]}
const saved={requestId:id,rulesVersion:custom.rulesVersion,privateRoomCode:code}
const ticket={...saved,state:'Matched',matchId:mid,enqueuedAtUtc:'2026-12-03T09:00:00Z'}
const match:ArenaMatch={...custom,matchId:mid,mode:'PvP',state:'Running',version:'1',currency:'USD',createdAtUtc:'2026-12-03T09:00:00Z',warmupEndsAtUtc:null,countdownEndsAtUtc:null,startedAtUtc:'2026-12-03T09:00:00Z',tradingEndsAtUtc:'2026-12-03T09:15:00Z',completedAtUtc:null,yourSlot:1,yourAccountId:id,participants:[{slot:1,isYou:true,isReady:true},{slot:2,isYou:false,isReady:true}]}
const api=(m=match,t=ticket)=>createLobbyApi(async url=>{const routes:Record<string,unknown>={'/api/arena/rules':rules,'/api/arena/queue/active':t,[`/api/arena/queue/${id}`]:t,[`/api/arena/matches/${mid}`]:m};return new Response(JSON.stringify(routes[String(url)]),{headers:{'content-type':'application/json'}})})
test('default invite stays backward compatible',()=>{expect(invitation(code,base.rulesVersion,rules)).toBe(code);expect(parseInvitation(code,rules)).toEqual({code,rulesVersion:base.rulesVersion})})
test('custom invite round trips immutable rules',()=>{expect(parseInvitation(invitation(code,custom.rulesVersion,rules),rules)).toEqual({code,rulesVersion:custom.rulesVersion})})
test('forged or malformed invite fails closed',()=>{expect(parseInvitation(code+'~unknown',rules)).toBeNull();expect(parseInvitation(code+'~'+custom.rulesVersion+'~extra',rules)).toBeNull();expect(parseInvitation('not-a-code',rules)).toBeNull()})
test('invalid or duplicate catalog fails closed',()=>{expect(()=>privatePresets({...rules,privatePresets:[base,base]})).toThrow();expect(()=>privatePresets({...rules,privatePresets:[{...base,startingCash:1}]})).toThrow()})
test('match terms must agree with selected reviewed rules',()=>{expect(matchRulesAgree(rules,match)).toBe(true);expect(matchRulesAgree(rules,{...match,startingCash:10000})).toBe(false);expect(matchRulesAgree(rules,{...match,tradingSeconds:300})).toBe(false)})
test('custom active ticket recovered with original terms',async()=>{const state=await readLobby(api(),null,new AbortController().signal);expect(state.saved).toEqual(saved);expect(state.match?.startingCash).toBe(25000)})
test('custom saved request rejects mismatched match terms',async()=>{await expect(readLobby(api({...match,tradingSeconds:300}),saved,new AbortController().signal)).rejects.toThrow('does not match')})
test('public recovery cannot use private-only rules',async()=>{await expect(readLobby(api(match,{...ticket,privateRoomCode:''}),null,new AbortController().signal)).rejects.toThrow('Invalid active Arena ticket')})

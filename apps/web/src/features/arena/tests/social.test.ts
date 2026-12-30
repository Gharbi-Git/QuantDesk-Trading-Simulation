import { expect, test } from 'vitest'
import { createSocialApi, pendingCount } from '../api/social'
import { mayAdoptGlobalTicket } from '../api/lobbyApi'
import type { LobbySnapshot, ArenaRules } from '../types/lobby'
import type { SocialInbox, SocialInvitation, SocialContact } from '../api/social'
const invite:SocialInvitation={id:'invite',kind:'Rematch',userId:'other',nickname:'Trader',state:'Pending',incoming:true,rulesVersion:'rules',expiresAtUtc:'2026-12-03T15:00:00Z',matchId:null,roomActive:false}
const contact:SocialContact={id:'contact',userId:'other',nickname:'Trader',incoming:true,state:'Pending',presence:'Hidden'}
const inbox:SocialInbox={serverNowUtc:'2026-12-03T14:59:00Z',contacts:[contact],invitations:[invite]}
const signal=new AbortController().signal
const json=(data:unknown,status=200)=>new Response(JSON.stringify(data),{status,headers:{'content-type':'application/json'}})
test('global inbox is owner-scoped, has no retained ticket dependency or Arena heartbeat',async()=>{
  const api=createSocialApi(async(url,init)=>{expect(url).toBe('/api/arena/social/inbox');expect(init?.method).toBe('GET');expect(init?.credentials).toBe('same-origin');expect(init?.cache).toBe('no-store');return json(inbox)})
  expect(await api.inbox(signal)).toEqual(inbox)
})
test('pending badge counts incoming requests only',()=>{
  expect(pendingCount(inbox)).toBe(2)
  expect(pendingCount({...inbox,contacts:[{...contact,state:'Accepted'}],invitations:[{...invite,incoming:false},{...invite,state:'Expired'},{...invite,state:'Accepted',roomActive:true}]})).toBe(0)
  expect(pendingCount(null)).toBe(0)
})
test('direct challenge carries stable client request and reviewed rules; no owner identity supplied',async()=>{
  const api=createSocialApi(async(url,init)=>{
    if(url==='/api/auth/csrf')return json({csrfToken:'token'})
    expect(url).toBe('/api/arena/social/challenges');expect(init?.method).toBe('POST');expect(new Headers(init?.headers).get('X-CSRF-TOKEN')).toBe('token')
    expect(JSON.parse(String(init?.body))).toEqual({requestId:'request',recipientId:'other',rulesVersion:'reviewed'})
    return json({state:'Pending',matchId:null})
  })
  expect(await api.requestChallenge('request','other','reviewed',signal)).toEqual({state:'Pending',matchId:null})
})
test('contact actions and challenge actions use correct endpoints',async()=>{
  const calls:string[]=[]
  const api=createSocialApi(async(url,init)=>{if(url==='/api/auth/csrf')return json({csrfToken:'token'});calls.push(`${url}:${JSON.parse(String(init?.body)).action}`);return json({state:'Accepted',matchId:null})})
  await api.contactDecision('contact','accept',signal);await api.challengeDecision('invite','decline',signal)
  expect(calls).toEqual(['/api/arena/social/contacts/contact/decision:accept','/api/arena/social/challenges/invite/decision:decline'])
})
test('rematch decision delegates to existing authoritative endpoint',async()=>{
  const api=createSocialApi(async(url,init)=>{if(url==='/api/auth/csrf')return json({csrfToken:'token'});expect(url).toBe('/api/arena/matches/old/rematch');expect(JSON.parse(String(init?.body))).toEqual({accept:true});return json({state:'Created'})})
  expect((await api.rematchDecision('old',true,signal)).state).toBe('Created')
})
test('missing CSRF token prevents sending mutation',async()=>{
  let requests=0;const api=createSocialApi(async()=>{requests++;return json({})})
  await expect(api.requestContact('request','other',signal)).rejects.toThrow('Missing CSRF token');expect(requests).toBe(1)
})
test('conflicts surface server error without inventing a successful room',async()=>{
  const api=createSocialApi(async(url)=>url==='/api/auth/csrf'?json({csrfToken:'token'}):json({error:'Player unavailable'},409))
  await expect(api.challengeDecision('invite','accept',signal)).rejects.toMatchObject({status:409,message:'Player unavailable'})
})

test('global room can replace only a verified terminal ticket, not a live or uncertain request',()=>{
  const rules={} as ArenaRules
  const old:LobbySnapshot={rules,saved:{requestId:'old',rulesVersion:'r'},ticket:{requestId:'old',rulesVersion:'r',state:'Cancelled',matchId:null,enqueuedAtUtc:''},match:null,readiness:null}
  const next:LobbySnapshot={rules,saved:{requestId:'new',rulesVersion:'r'},ticket:{requestId:'new',rulesVersion:'r',state:'Waiting',matchId:null,enqueuedAtUtc:''},match:null,readiness:null}
  expect(mayAdoptGlobalTicket(old,next)).toBe(true)
  expect(mayAdoptGlobalTicket({...old,ticket:null},next)).toBe(false)
  expect(mayAdoptGlobalTicket(next,old)).toBe(false)
  expect(mayAdoptGlobalTicket(old,{...next,ticket:null})).toBe(false)
  expect(mayAdoptGlobalTicket(old,{...next,saved:old.saved})).toBe(false)
})

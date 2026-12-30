import { expect, test } from 'vitest'
import { createLobbyApi, ticketKey } from '../api/lobbyApi'
import { readIncomingRematch } from '../api/rematchNotice'
import type { ArenaRematch } from '../types/lobby'
const id = '10000000-0000-4000-8000-000000000001'
const matchId = '20000000-0000-4000-8000-000000000002'
const rules = { mode:'PvP', rulesVersion:'arena-pvp-local-v1', startingCash:10000, currency:'USD', warmupSeconds:5, countdownSeconds:5, tradingSeconds:300, funding:'IndependentVirtualCapital', readinessEnabled:false, tradingEnabled:true, rematchEnabled:true }
const saved = { requestId:id, rulesVersion:rules.rulesVersion }
const ticket = { ...saved, state:'Matched', matchId }
const match = { matchId, mode:'PvP', state:'Completed', rulesVersion:rules.rulesVersion, startingCash:10000, currency:'USD', participants:[{slot:1,isYou:true},{slot:2,isYou:false}] }
const incoming: ArenaRematch = {state:'Pending',yourAccepted:false,opponentAccepted:true,expiresAtUtc:null,nextMatchId:null,nextTicket:null}
function fixture(view: ArenaRematch = incoming, clearDuringRead = false) {
  const calls: string[] = []
  let retained = true
  const storage = {getItem:(key:string) => retained && key===ticketKey('alice') ? JSON.stringify(saved) : null}
  const fetcher: typeof fetch = async (url, init) => {
    expect(init?.method).toBe('GET')
    const path = String(url); calls.push(path)
    const routes: Record<string, unknown> = {'/api/arena/rules':rules,[`/api/arena/queue/${id}`]:ticket,[`/api/arena/matches/${matchId}?contact=false`]:match,[`/api/arena/matches/${matchId}/rematch`]:view}
    if (!(path in routes)) throw new Error(`Unexpected request ${path}`)
    if (clearDuringRead && path.endsWith('/rematch')) retained = false
    return new Response(JSON.stringify(routes[path]),{headers:{'content-type':'application/json'}})
  }
  return {calls, storage, api:createLobbyApi(fetcher)}
}
test('incoming invitation uses retained owner ticket and GETs without contact', async () => {
  const f = fixture()
  expect(await readIncomingRematch(f.api,f.storage,'alice',new AbortController().signal)).toBe(matchId)
  expect(f.calls).toEqual(['/api/arena/rules',`/api/arena/queue/${id}`,`/api/arena/matches/${matchId}?contact=false`,`/api/arena/matches/${matchId}/rematch`])
})
test('other owner or absent ticket makes no network request', async () => {
  const f = fixture()
  expect(await readIncomingRematch(f.api,f.storage,'bob',new AbortController().signal)).toBeNull()
  expect(f.calls).toEqual([])
})
test('outgoing, available, expired, declined and created are not incoming invites', async () => {
  for (const view of [{...incoming,yourAccepted:true,opponentAccepted:false}, {...incoming,state:'Available'}, {...incoming,state:'Expired'}, {...incoming,state:'Declined'}, {...incoming,state:'Created'}] as ArenaRematch[]) {
    const f = fixture(view)
    expect(await readIncomingRematch(f.api,f.storage,'alice',new AbortController().signal)).toBeNull()
  }
})
test('a ticket cleared during the request cannot produce a stale invitation', async () => {
  const f = fixture(incoming,true)
  expect(await readIncomingRematch(f.api,f.storage,'alice',new AbortController().signal)).toBeNull()
})

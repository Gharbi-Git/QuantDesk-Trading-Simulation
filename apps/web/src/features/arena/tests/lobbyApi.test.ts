import { expect, test } from 'vitest'
import { roomScreen } from '../api/roomScreen'
import { ArenaHttpError, createLobbyApi, loadTicket, mayConfirm, readLobby, retainTicket, terminal, retryableLobbyRead, sameTicket } from '../api/lobbyApi'
import type { ArenaMatch, ArenaReadiness, ArenaRules, ArenaTicket, LobbySnapshot } from '../types/lobby'
const id = '10000000-0000-4000-8000-000000000001'
const matchId = '20000000-0000-4000-8000-000000000002'
const rules: ArenaRules = { mode: 'PvP', rulesVersion: 'arena-pvp-local-v1', startingCash: 10000, currency: 'USD', warmupSeconds: 5, countdownSeconds: 5, tradingSeconds: 300, funding: 'IndependentVirtualCapital', readinessEnabled: true, tradingEnabled: false }
const saved = { requestId: id, rulesVersion: rules.rulesVersion }
const ticket: ArenaTicket = { ...saved, state: 'Matched', matchId, enqueuedAtUtc: '2026-01-01T00:00:00Z' }
const participants = [{ slot: 1, isYou: true, isReady: false }, { slot: 2, isYou: false, isReady: false }]
const match: ArenaMatch = { matchId, mode: 'PvP', state: 'Waiting', rulesVersion: rules.rulesVersion, version: '9007199254740993', startingCash: 10000, currency: 'USD', createdAtUtc: '2026-01-01T00:00:00Z', warmupEndsAtUtc: null, countdownEndsAtUtc: null, startedAtUtc: null, tradingEndsAtUtc: null, completedAtUtc: null, yourSlot: 1, yourAccountId: null, participants }
const readiness: ArenaReadiness = { matchId, state: 'Waiting', version: match.version, confirmationDeadlineUtc: '2026-01-01T00:01:00Z', yourConfirmed: false, participants: participants.map(p => ({ ...p, confirmed: false })), warmupEndsAtUtc: null, tradingEnabled: false }
const snapshot: LobbySnapshot = { rules, saved, ticket, match, readiness }
const signal = () => new AbortController().signal
function storage() { const map = new Map<string, string>(); return { getItem: (k: string) => map.get(k) ?? null, setItem: (k: string, v: string) => { map.set(k, v) } } }
function response(data: unknown, status = 200) { return new Response(JSON.stringify(data), { status, headers: { 'content-type': 'application/json' } }) }
function fake(routes: Record<string, Response>) {
  const calls: { path: string; init?: RequestInit }[] = []
  const fetcher: typeof fetch = async (url, init) => { const path = String(url); calls.push({ path, init }); const reply = routes[path]; if (!reply) throw new Error(`Unexpected request ${path}`); return reply.clone() }
  return { calls, api: createLobbyApi(fetcher) }
}
test('persist and reuse request identity; isolate accounts', () => {
  const store = storage()
  expect(retainTicket(store, 'alice', rules.rulesVersion, () => id)).toEqual(saved)
  expect(loadTicket(store, 'alice')).toEqual(saved)
  expect(loadTicket(store, 'bob')).toBeNull()
  expect(retainTicket(store, 'alice', rules.rulesVersion, () => { throw new Error('Unexpected new ID') })).toEqual(saved)
  expect(() => retainTicket(store, 'alice', 'different', () => matchId)).toThrow()
})
test('failed storage write blocks untracked request', () => {
  expect(() => retainTicket({ getItem: () => null, setItem: () => { throw new Error('storage unavailable') } }, 'alice', rules.rulesVersion, () => id)).toThrow('storage unavailable')
})
test('enqueue uses same-origin cookies, CSRF and exact request fields', async () => {
  const { api, calls } = fake({ '/api/auth/csrf': response({ csrfToken: 'token' }), '/api/arena/queue': response(ticket) })
  await api.enqueue(saved, signal())
  expect(calls.map(c => c.path)).toEqual(['/api/auth/csrf', '/api/arena/queue'])
  expect(calls[1].init?.credentials).toBe('same-origin')
  expect(calls[1].init?.method).toBe('POST')
  expect(new Headers(calls[1].init?.headers).get('X-CSRF-TOKEN')).toBe('token')
  expect(JSON.parse(String(calls[1].init?.body))).toEqual(saved)
})
test('missing CSRF token stops mutation', async () => {
  const { api, calls } = fake({ '/api/auth/csrf': response({}) })
  await expect(api.enqueue(saved, signal())).rejects.toThrow('Missing CSRF token')
  expect(calls.length).toBe(1)
})
test('matched ticket reads match and readiness without any POST', async () => {
  const { api, calls } = fake({ '/api/arena/rules': response(rules), [`/api/arena/queue/${id}`]: response(ticket), [`/api/arena/matches/${matchId}`]: response(match), [`/api/arena/matches/${matchId}/readiness`]: response(readiness) })
  expect(await readLobby(api, saved, signal())).toEqual(snapshot)
  expect(calls.map(c => c.init?.method)).toEqual(['GET', 'GET', 'GET', 'GET'])
})
test('disabled readiness cannot confirm or query readiness', async () => {
  const { api, calls } = fake({ '/api/arena/rules': response({ ...rules, readinessEnabled: false }), [`/api/arena/queue/${id}`]: response(ticket), [`/api/arena/matches/${matchId}`]: response(match) })
  const result = await readLobby(api, saved, signal())
  expect(result.readiness).toBeNull()
  expect(mayConfirm(result)).toBe(false)
  expect(calls.length).toBe(3)
})
test('missing ticket preserves identity; disabled API fails closed', async () => {
  const first = fake({ '/api/arena/rules': response(rules), [`/api/arena/queue/${id}`]: response({}, 404) })
  const result = await readLobby(first.api, saved, signal())
  expect(result.saved).toEqual(saved)
  expect(result.ticket).toBeNull()
  expect(terminal(result)).toBe(false)
  await expect(readLobby(fake({ '/api/arena/rules': response({}, 404) }).api, saved, signal())).rejects.toBeInstanceOf(ArenaHttpError)
})
test('mismatched ticket rejected', async () => {
  const { api } = fake({ '/api/arena/rules': response(rules), [`/api/arena/queue/${id}`]: response({ ...ticket, requestId: matchId }) })
  await expect(readLobby(api, saved, signal())).rejects.toThrow('does not match')
})
test('readiness keeps exact version string and honors deadline and terminal state', async () => {
  expect(mayConfirm(snapshot, Date.parse('2026-01-01T00:00:59Z'))).toBe(true)
  expect(mayConfirm(snapshot, Date.parse(readiness.confirmationDeadlineUtc))).toBe(false)
  expect(mayConfirm({ ...snapshot, readiness: { ...readiness, yourConfirmed: true } }, 0)).toBe(false)
  expect(terminal(snapshot)).toBe(false)
  expect(terminal({ ...snapshot, match: { ...match, state: 'Completed' } })).toBe(true)
  const { api, calls } = fake({ '/api/auth/csrf': response({ csrfToken: 'token' }), [`/api/arena/matches/${matchId}/ready`]: response(readiness) })
  await api.confirm(matchId, readiness.version, signal())
  expect(JSON.parse(String(calls[1].init?.body))).toEqual({ expectedVersion: '9007199254740993' })
})
test('HTML fallback not mistaken for API', async () => {
  const { api } = fake({ '/api/arena/rules': new Response('<html></html>', { headers: { 'content-type': 'text/html' } }) })
  await expect(readLobby(api, null, signal())).rejects.toThrow('unexpected response')
})

const sharedRules = { ...rules, readinessEnabled: false, roomEnabled: true, canLeaveUnfundedMatch: true }
const room = { matchId, version: '0', startEnabled: false, participants: participants.map(p => ({ slot: p.slot, isYou: p.isYou, displayName: p.isYou ? 'Alice' : 'Bob', ready: false })) }
test('exclusive screens: home, searching, room, recovery, finished', () => {
  expect(roomScreen({ ...snapshot, saved: null, ticket: null, match: null })).toBe('home')
  expect(roomScreen({ ...snapshot, ticket: { ...ticket, state: 'Waiting', matchId: null }, match: null })).toBe('search')
  expect(roomScreen(snapshot)).toBe('room')
  expect(roomScreen({ ...snapshot, ticket: null, match: null })).toBe('recover')
  expect(roomScreen({ ...snapshot, match: { ...match, state: 'Cancelled' } })).toBe('finished')
})
test('recover existing match across browsers with no saved request', async () => {
  const { api, calls } = fake({ '/api/arena/rules': response(sharedRules), '/api/arena/queue/active': response(ticket), [`/api/arena/queue/${id}`]: response(ticket), [`/api/arena/matches/${matchId}`]: response(match), [`/api/arena/matches/${matchId}/room`]: response(room) })
  const result = await readLobby(api, null, signal())
  expect(result.saved).toEqual(saved)
  expect(result.room).toEqual(room)
  expect(roomScreen(result)).toBe('room')
  expect(calls.every(c => c.init?.method === 'GET')).toBe(true)
})
test('room ready and unready are explicit own-state requests, with exact version and CSRF', async () => {
  const { api, calls } = fake({ '/api/auth/csrf': response({ csrfToken: 'token' }), [`/api/arena/matches/${matchId}/room/ready`]: response(room) })
  await api.setReady(matchId, true, '9007199254740993', signal())
  await api.setReady(matchId, false, '9007199254740994', signal())
  expect(JSON.parse(String(calls[1].init?.body))).toEqual({ ready: true, expectedVersion: '9007199254740993' })
  expect(JSON.parse(String(calls[3].init?.body))).toEqual({ ready: false, expectedVersion: '9007199254740994' })
  expect(new Headers(calls[1].init?.headers).get('X-CSRF-TOKEN')).toBe('token')
})
test('room cancellation between reads automatically shows terminal screen', async () => {
  let reads = 0
  const fetcher: typeof fetch = async (url) => {
    switch(String(url)) {
      case '/api/arena/rules': return response(sharedRules)
      case `/api/arena/queue/${id}`: return response(ticket)
      case `/api/arena/matches/${matchId}`: return response(reads++ === 0 ? match : { ...match, state: 'Cancelled' })
      case `/api/arena/matches/${matchId}/room`: return response({}, 404)
      default: throw new Error('Unexpected request')
    }
  }
  expect(roomScreen(await readLobby(createLobbyApi(fetcher), saved, signal()))).toBe('finished')
})
test('invalid room membership or premature start capability fails closed', async () => {
  const { api } = fake({ '/api/arena/rules': response(sharedRules), [`/api/arena/queue/${id}`]: response(ticket), [`/api/arena/matches/${matchId}`]: response(match), [`/api/arena/matches/${matchId}/room`]: response({ ...room, startEnabled: true }) })
  await expect(readLobby(api, saved, signal())).rejects.toThrow('Invalid Arena room response')
})


test('preparing, trading and finalizing are exclusive screens and only follow server state', () => {
  expect(roomScreen({ ...snapshot, match: { ...match, state: 'Warmup' } })).toBe('preparing')
  expect(roomScreen({ ...snapshot, match: { ...match, state: 'Countdown' } })).toBe('preparing')
  expect(roomScreen({ ...snapshot, match: { ...match, state: 'Running' } })).toBe('trading')
  expect(roomScreen({ ...snapshot, match: { ...match, state: 'Finalizing' } })).toBe('finalizing')
})


test('enabled room start requires exact revisions and sends only those revisions', async () => {
  const live = {...room, startEnabled:true, matchVersion:match.version, firstVersion:'9007199254740994', secondVersion:'3'}
  const { api, calls } = fake({ '/api/arena/rules':response({...sharedRules,tradingEnabled:true}), [`/api/arena/queue/${id}`]:response(ticket), [`/api/arena/matches/${matchId}`]:response(match), [`/api/arena/matches/${matchId}/room`]:response(live), '/api/auth/csrf':response({csrfToken:'token'}), [`/api/arena/matches/${matchId}/start`]:response({matchId,state:'Warmup'}) })
  const snap = await readLobby(api,saved,signal())
  expect(snap.room).toEqual(live)
  await api.start(live,signal())
  expect(JSON.parse(String(calls.at(-1)?.init?.body))).toEqual({matchVersion:match.version,firstVersion:'9007199254740994',secondVersion:'3'})
  expect(new Headers(calls.at(-1)?.init?.headers).get('X-CSRF-TOKEN')).toBe('token')
})


test('private host and guest retain exact invite intent and use CSRF', async () => {
  const store=storage()
  const host=retainTicket(store,'host',rules.rulesVersion,()=>id,id)
  expect(loadTicket(store,'host')).toEqual(host)
  const guest=retainTicket(store,'guest',rules.rulesVersion,()=>matchId,id)
  const {api,calls}=fake({'/api/auth/csrf':response({csrfToken:'token'}),'/api/arena/private-rooms':response(ticket)})
  await api.privateRoom(host,signal()); await api.privateRoom(guest,signal())
  expect(JSON.parse(String(calls[1].init?.body))).toEqual({requestId:id,rulesVersion:rules.rulesVersion,code:null})
  expect(JSON.parse(String(calls[3].init?.body))).toEqual({requestId:matchId,rulesVersion:rules.rulesVersion,code:id})
  expect(new Headers(calls[3].init?.headers).get('X-CSRF-TOKEN')).toBe('token')
  expect(sameTicket(host,{...host,privateRoomCode:matchId})).toBe(false)
})
test('private ticket recovered across browsers without converting to public queue', async()=>{
  const privateTicket={...ticket,privateRoomCode:id,state:'Waiting',matchId:null}
  const {api}=fake({'/api/arena/rules':response({...sharedRules,privateRoomsEnabled:true}),'/api/arena/queue/active':response(privateTicket),[`/api/arena/queue/${id}`]:response(privateTicket)})
  const result=await readLobby(api,null,signal())
  expect(result.saved).toEqual({...saved,privateRoomCode:id})
  expect(roomScreen(result)).toBe('search')
})
test('capacity conflicts preserve actionable error while transient reads reconnect', async()=>{
  const {api}=fake({'/api/auth/csrf':response({csrfToken:'token'}),[`/api/arena/matches/${matchId}/start`]:response({error:'All trading slots occupied.',code:'capacity'},409)})
  await expect(api.start({...room,matchVersion:'1',firstVersion:'1',secondVersion:'1'},signal())).rejects.toThrow('All trading slots occupied.')
  expect(retryableLobbyRead(new ArenaHttpError(503))).toBe(true)
  expect(retryableLobbyRead(new TypeError('network'))).toBe(true)
  expect(retryableLobbyRead(new ArenaHttpError(401))).toBe(false)
  expect(retryableLobbyRead(new ArenaHttpError(409))).toBe(false)
})

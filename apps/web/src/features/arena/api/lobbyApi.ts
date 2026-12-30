import { privatePresets, presetFor, matchRulesAgree } from './privateRules'
import type { ArenaRematch, ArenaVisibility, ArenaOpponent, ArenaForfeiture, ArenaMatch, ArenaReadiness, ArenaRoom, ArenaRules, ArenaTicket, LobbySnapshot, SavedTicket } from '../types/lobby'

export class ArenaHttpError extends Error {
  constructor(readonly status: number, readonly detail?: string, readonly code?: string) { super(detail || `Arena request failed (HTTP ${status}).`) }
}
export function lobbyError(error: unknown): string {
  if (error instanceof ArenaHttpError) {
    if (error.detail) return error.detail
    switch (error.status) {
      case 401: return 'Your session expired. Sign in again to continue.'
      case 403: return 'Arena is restricted to authorized players.'
      case 404: return 'Arena feature or record not found.'
      case 409: return 'The match or queue changed. Refresh before retrying.'
      case 503: return 'Arena database or service unavailable. Your saved request has been retained.'
    }
  }
  return error instanceof Error ? error.message : 'Arena request failed.'
}
export function isUuid(value: unknown): value is string {
  return typeof value === 'string' && /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i.test(value) && value !== '00000000-0000-0000-0000-000000000000'
}
export function ticketKey(owner: string): string { return `quantdesk.arena.ticket.v1:${owner}` }
export function loadTicket(storage: Pick<Storage, 'getItem'>, owner: string): SavedTicket | null {
  const raw = storage.getItem(ticketKey(owner))
  if (raw === null) return null
  let value: Partial<SavedTicket> | null
  try { value = JSON.parse(raw) as Partial<SavedTicket> | null } catch { throw new Error('Saved Arena ticket is invalid. Contact the local operator; do not clear it blindly.') }
  if (!value || !isUuid(value.requestId) || typeof value.rulesVersion !== 'string' || !value.rulesVersion)
    throw new Error('Saved Arena ticket is invalid. Contact the local operator; do not clear it blindly.')
  if (value.privateRoomCode !== undefined && !isUuid(value.privateRoomCode)) throw new Error('Saved private room code is invalid.')
  return { requestId: value.requestId, rulesVersion: value.rulesVersion, ...(value.privateRoomCode ? {privateRoomCode:value.privateRoomCode} : {}) }
}
export function retainTicket(storage: Pick<Storage, 'getItem' | 'setItem'>, owner: string, rulesVersion: string, makeId: () => string, privateCode?: string): SavedTicket {
  const existing = loadTicket(storage, owner)
  if (existing) {
    if (existing.rulesVersion !== rulesVersion) throw new Error('Saved request belongs to another ruleset. Contact the local operator.')
    return existing
  }
  const saved: SavedTicket = { requestId: makeId(), rulesVersion, ...(privateCode ? {privateRoomCode:privateCode} : {}) }
  if (privateCode && !isUuid(privateCode)) throw new Error('Invalid private room code.')
  if (!isUuid(saved.requestId)) throw new Error('Could not create a valid Arena request ID.')
  // Persist BEFORE transmitting the request; never silently replace an uncertain ID.
  storage.setItem(ticketKey(owner), JSON.stringify(saved))
  return saved
}
export function sameTicket(a: SavedTicket | ArenaTicket | null, b: SavedTicket | ArenaTicket | null): boolean {
  return a?.requestId === b?.requestId && a?.rulesVersion === b?.rulesVersion && (a?.privateRoomCode ?? null) === (b?.privateRoomCode ?? null)
}
export function retryableLobbyRead(error: unknown): boolean {
  return error instanceof ArenaHttpError ? [408,429,502,503,504].includes(error.status) : error instanceof TypeError || (error instanceof DOMException && error.name === 'TimeoutError')
}
export function terminal(snapshot: LobbySnapshot): boolean {
  return snapshot.ticket?.state === 'Cancelled' || (snapshot.ticket?.state === 'Matched' &&
    snapshot.match?.matchId === snapshot.ticket.matchId && ['Completed', 'Cancelled'].includes(snapshot.match.state))
}
// The server-issued active ticket can supersede an old report, never an
// unresolved local submission or a currently active competition.
export function mayAdoptGlobalTicket(current:LobbySnapshot, active:LobbySnapshot):boolean {
  return terminal(current) && !!active.saved && !!active.ticket && !terminal(active) &&
    sameTicket(active.saved,active.ticket) && !sameTicket(current.saved,active.saved)
}
export function mayLeave(snapshot: LobbySnapshot): boolean {
  return snapshot.rules.canLeaveUnfundedMatch === true && snapshot.ticket?.state === 'Matched' &&
    snapshot.match?.matchId === snapshot.ticket.matchId && snapshot.match.state === 'Waiting' &&
    snapshot.match.participants.every(p => !p.isReady) && snapshot.match.yourAccountId === null
}
export function mayConfirm(snapshot: LobbySnapshot, now = Date.now()): boolean {
  const r = snapshot.readiness
  return snapshot.rules.readinessEnabled && !!r && snapshot.match?.matchId === r.matchId &&
    snapshot.match.state === 'Waiting' && r.state === 'Waiting' && !r.yourConfirmed &&
    /^\d+$/.test(r.version) && now < Date.parse(r.confirmationDeadlineUtc)
}

async function json<T>(fetcher: typeof fetch, url: string, signal: AbortSignal, body?: object, allowEmpty = false): Promise<T> {
  let headers: Record<string, string> = { Accept: 'application/json' }
  if (body !== undefined) {
    const token = await json<{ csrfToken?: string }>(fetcher, '/api/auth/csrf', signal)
    if (!token.csrfToken) throw new Error('Missing CSRF token. Request not sent.')
    headers = { ...headers, 'Content-Type': 'application/json', 'X-CSRF-TOKEN': token.csrfToken }
  }
  const response = await fetcher(url, { credentials: 'same-origin', cache: 'no-store', signal,
    redirect: 'error', headers, method: body === undefined ? 'GET' : 'POST',
    ...(body === undefined ? {} : { body: JSON.stringify(body) }) })
  if (response.status === 204 && allowEmpty) return null as T
  if (!response.ok) {
    let detail: string | undefined, code: string | undefined
    if (response.headers.get('content-type')?.includes('application/json')) {
      try { const data = await response.json(); if (typeof data?.error === 'string' && data.error.length <= 300) detail=data.error; if(typeof data?.code==='string') code=data.code } catch { /* use status */ }
    }
    throw new ArenaHttpError(response.status,detail,code)
  }
  if (!response.headers.get('content-type')?.includes('application/json')) throw new Error('Arena API returned an unexpected response.')
  return await response.json() as T
}
const root = '/api/arena'
export function createLobbyApi(fetcher: typeof fetch = fetch) {
  const get = <T>(path: string, signal: AbortSignal) => json<T>(fetcher, root + path, signal)
  const post = <T>(path: string, body: object, signal: AbortSignal) => json<T>(fetcher, root + path, signal, body)
  return {
    privateRoom: (saved: SavedTicket, signal: AbortSignal) => post<ArenaTicket>('/private-rooms', {requestId:saved.requestId,rulesVersion:saved.rulesVersion,code:saved.privateRoomCode===saved.requestId?null:saved.privateRoomCode},signal),
    active: (signal: AbortSignal) => json<ArenaTicket|null>(fetcher, root + '/queue/active', signal, undefined, true),
    room: (id: string, signal: AbortSignal) => get<ArenaRoom>(`/matches/${encodeURIComponent(id)}/room`, signal),
    start: (room: ArenaRoom, signal: AbortSignal) => post<{ matchId: string; state: string }>(`/matches/${encodeURIComponent(room.matchId)}/start`, { matchVersion: room.matchVersion, firstVersion: room.firstVersion, secondVersion: room.secondVersion }, signal),
    setReady: (id: string, ready: boolean, version: string, signal: AbortSignal) => post<ArenaRoom>(`/matches/${encodeURIComponent(id)}/room/ready`, { ready, expectedVersion: version }, signal),
    rules: (signal: AbortSignal) => get<ArenaRules>('/rules', signal),
    ticket: (id: string, signal: AbortSignal) => get<ArenaTicket>(`/queue/${encodeURIComponent(id)}`, signal),
    enqueue: (saved: SavedTicket, signal: AbortSignal) => post<ArenaTicket>('/queue', saved, signal),
    cancel: (id: string, signal: AbortSignal) => post<ArenaTicket>(`/queue/${encodeURIComponent(id)}/cancel`, {}, signal),
    match: (id: string, signal: AbortSignal, contact=true) => get<ArenaMatch>(`/matches/${encodeURIComponent(id)}${contact?'':'?contact=false'}`, signal),
    rematch: (id:string,signal:AbortSignal) => get<ArenaRematch>(`/matches/${encodeURIComponent(id)}/rematch`,signal),
    consentRematch: (id:string,accept:boolean,signal:AbortSignal) => post<ArenaRematch>(`/matches/${encodeURIComponent(id)}/rematch`,{accept},signal),
    profileVisibility: (signal:AbortSignal) => get<ArenaVisibility>('/profile-visibility',signal),
    setProfileVisibility: (value:ArenaVisibility,signal:AbortSignal) => post<ArenaVisibility>('/profile-visibility',value,signal),
    opponent: (id:string,signal:AbortSignal) => get<ArenaOpponent>(`/matches/${encodeURIComponent(id)}/opponent`,signal),
    surrender: (id: string, signal: AbortSignal) => post<ArenaForfeiture>(`/matches/${encodeURIComponent(id)}/surrender`,{},signal),
    readiness: (id: string, signal: AbortSignal) => get<ArenaReadiness>(`/matches/${encodeURIComponent(id)}/readiness`, signal),
    confirm: (id: string, version: string, signal: AbortSignal) => post<ArenaReadiness>(`/matches/${encodeURIComponent(id)}/ready`, { expectedVersion: version }, signal),
  }
}
export async function readLobby(api: ReturnType<typeof createLobbyApi>, saved: SavedTicket | null, signal: AbortSignal, contact=true): Promise<LobbySnapshot> {
  const rules = await api.rules(signal)
  if (rules.mode !== 'PvP' || rules.funding !== 'IndependentVirtualCapital' || typeof rules.rulesVersion !== 'string' ||
      !Number.isFinite(rules.startingCash) || rules.startingCash <= 0 || rules.currency !== 'USD' ||
      ![rules.warmupSeconds, rules.countdownSeconds, rules.tradingSeconds].every(n => Number.isFinite(n) && n >= 0) ||
      rules.countdownSeconds <= 0 || rules.tradingSeconds <= 0 || typeof rules.readinessEnabled !== 'boolean' || typeof rules.tradingEnabled !== 'boolean')
    throw new Error('Unsupported Arena rules response.')
  privatePresets(rules)
  const snapshot: LobbySnapshot = { rules, saved, ticket: null, match: null, readiness: null }
  if (!saved && rules.roomEnabled) {
    try {
      const active = await api.active(signal)
      if (active === null) return snapshot
      if (!isUuid(active.requestId) || (!presetFor(rules,active.rulesVersion) || (!active.privateRoomCode && active.rulesVersion!==rules.rulesVersion))) throw new Error('Invalid active Arena ticket.')
      if (active.privateRoomCode != null && !isUuid(active.privateRoomCode)) throw new Error('Invalid active private room code.')
      saved = { requestId: active.requestId, rulesVersion: active.rulesVersion, ...(active.privateRoomCode ? {privateRoomCode:active.privateRoomCode} : {}) }
      snapshot.saved = saved
    } catch (error) {
      if (!(error instanceof ArenaHttpError && error.status === 404)) throw error
    }
  }
  if (!saved) return snapshot
  if (!presetFor(rules,saved.rulesVersion) || (!saved.privateRoomCode && saved.rulesVersion!==rules.rulesVersion)) throw new Error('Saved Arena rules are unavailable. Do not discard the saved request.')
  try { snapshot.ticket = await api.ticket(saved.requestId, signal) }
  catch (error) {
    if (error instanceof ArenaHttpError && error.status === 404) return snapshot
    throw error
  }
  const ticket = snapshot.ticket
  if (!sameTicket(saved, ticket) || !['Waiting', 'Matched', 'Cancelled'].includes(ticket.state)) throw new Error('Arena ticket response does not match the saved request.')
  if (ticket.state === 'Matched') {
    if (!isUuid(ticket.matchId)) throw new Error('Matched ticket has no valid match ID.')
    snapshot.match = await api.match(ticket.matchId, signal, contact)
    if (snapshot.match.matchId !== ticket.matchId || snapshot.match.mode !== 'PvP' || snapshot.match.rulesVersion !== saved.rulesVersion || !matchRulesAgree(rules,snapshot.match) ||
        !['Waiting', 'Ready', 'Warmup', 'Countdown', 'Running', 'Finalizing', 'Completed', 'Cancelled'].includes(snapshot.match.state) ||
        !Array.isArray(snapshot.match.participants) || snapshot.match.participants.length !== 2 ||
        snapshot.match.participants.filter(p => p.isYou === true).length !== 1)
      throw new Error('Arena match response does not match the ticket.')
    if(rules.rematchEnabled && snapshot.match.state==='Completed') {
      const rematch=await api.rematch(ticket.matchId,signal)
      if(!['Available','Pending','Declined','Expired','Created'].includes(rematch.state)||typeof rematch.yourAccepted!=='boolean'||typeof rematch.opponentAccepted!=='boolean'||
        (rematch.nextTicket && (rematch.state!=='Created'||!rematch.yourAccepted||!rematch.opponentAccepted||rematch.nextTicket.state!=='Matched'||rematch.nextTicket.matchId!==rematch.nextMatchId||!isUuid(rematch.nextMatchId)||!isUuid(rematch.nextTicket.requestId)||!isUuid(rematch.nextTicket.privateRoomCode)||rematch.nextTicket.rulesVersion!==saved.rulesVersion)))throw new Error('Invalid rematch response.')
      snapshot.rematch=rematch
    }
    if (rules.roomEnabled && snapshot.match.state === 'Waiting') {
      try {
        const room = await api.room(ticket.matchId, signal)
        if (room.matchId !== ticket.matchId || !/^\d+$/.test(room.version) || typeof room.startEnabled !== 'boolean' ||
            (room.startEnabled && (!rules.tradingEnabled || ![room.matchVersion, room.firstVersion, room.secondVersion].every(v => typeof v === 'string' && /^\d+$/.test(v)))) ||
            !Array.isArray(room.participants) || room.participants.length !== 2 ||
            room.participants.filter(p => p.isYou === true).length !== 1 ||
            room.participants.some(p => typeof p.ready !== 'boolean' || typeof p.displayName !== 'string' ||
                !snapshot.match!.participants.some(m => m.slot === p.slot && m.isYou === p.isYou)))
          throw new Error('Invalid Arena room response.')
        snapshot.room = room
      } catch (error) {
        // Match may have been cancelled between the two reads. Reconcile before rendering a room.
        if (!(error instanceof ArenaHttpError && error.status === 404)) throw error
        snapshot.match = await api.match(ticket.matchId, signal, contact)
        if (snapshot.match.state === 'Waiting') throw error
      }
    }
    if (rules.readinessEnabled && snapshot.match.state === 'Waiting') {
      snapshot.readiness = await api.readiness(ticket.matchId, signal)
      if (snapshot.readiness.matchId !== ticket.matchId || !Array.isArray(snapshot.readiness.participants) ||
          snapshot.readiness.participants.length !== 2 || snapshot.readiness.participants.filter(p => p.isYou === true).length !== 1) throw new Error('Arena readiness response does not match the ticket.')
    }
  }
  return snapshot
}

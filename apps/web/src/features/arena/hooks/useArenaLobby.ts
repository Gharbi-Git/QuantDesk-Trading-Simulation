import { useEffect, useRef, useState } from 'react'
import { ArenaHttpError, retryableLobbyRead, createLobbyApi, loadTicket, lobbyError, mayAdoptGlobalTicket, mayConfirm, mayLeave, readLobby, retainTicket, sameTicket, terminal, ticketKey } from '../api/lobbyApi'
import { parseInvitation, presetFor } from '../api/privateRules'
import type { LobbySnapshot } from '../types/lobby'

export type LobbyAction = 'join' | 'private-create' | 'private-join' | 'rematch' | 'decline-rematch' | 'cancel' | 'confirm' | 'ready' | 'unready' | 'start' | 'clear' | 'surrender'
const api = createLobbyApi()
const pollMs = 2000

export function useArenaLobby(owner: string, liveRevision: number, contact=true, allowRematch=true) {
  const [snapshot, setSnapshot] = useState<LobbySnapshot | null>(null)
  const [readError, setReadError] = useState('')
  const [actionError, setActionError] = useState('')
  const [busy, setBusy] = useState(false)
  const [revision, setRevision] = useState(0)
  const read = useRef<AbortController | null>(null)
  const mutation = useRef<AbortController | null>(null)
  const reload = () => {
    read.current?.abort()
    setReadError('')
    setActionError('')
    setRevision(value => value + 1)
  }

  useEffect(() => {
    const changed = (event: StorageEvent) => {
      if (event.key === ticketKey(owner) || event.key === null) {
        read.current?.abort()
        setSnapshot(null)
        setRevision(value => value + 1)
      }
    }
    window.addEventListener('storage', changed)
    return () => {
      window.removeEventListener('storage', changed)
      mutation.current?.abort()
    }
  }, [owner])

  const followRematch = async (next:LobbySnapshot,signal:AbortSignal) => {
    const paired=next.rematch?.nextTicket
    if(!allowRematch||!navigator.locks||!paired||!terminal(next))return next
    // The server created both tickets in a single transaction after mutual consent.
    // A lost response or refresh recovers the exact new ticket, never a second match.
    const saved={requestId:paired.requestId,rulesVersion:paired.rulesVersion,privateRoomCode:paired.privateRoomCode!}
    localStorage.setItem(ticketKey(owner),JSON.stringify(saved))
    return await readLobby(api,saved,signal,contact)
  }
  useEffect(() => {
    if (busy) return
    const controller = new AbortController()
    read.current = controller
    let timer: ReturnType<typeof setTimeout> | undefined
    let failures = 0
    async function tick() {
      try {
        const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(10000)])
        const readAndRecover = async () => {
          const stored = loadTicket(localStorage, owner)
          const next = await readLobby(api, stored, signal, contact)
          signal.throwIfAborted()
          if (!stored && next.saved) retainTicket(localStorage, owner, next.saved.rulesVersion, () => next.saved!.requestId, next.saved.privateRoomCode)
          const followed=await followRematch(next,signal)
          // A global challenge/rematch may have paired both players while an old
          // completed report was retained. Replace only a verified terminal ticket,
          // under the same cross-tab lock as regular Arena mutations.
          if (allowRematch && navigator.locks && terminal(followed) && followed.rules.roomEnabled) {
            const active=await readLobby(api,null,signal,contact)
            signal.throwIfAborted()
            if(mayAdoptGlobalTicket(followed,active)) {
              localStorage.setItem(ticketKey(owner),JSON.stringify(active.saved))
              return active
            }
          }
          return followed
        }
        const next = navigator.locks
          ? await navigator.locks.request(ticketKey(owner), { signal }, readAndRecover)
          : await readAndRecover()
        if (controller.signal.aborted) return
        setSnapshot(next)
        setReadError('')
        failures = 0
        if (next.saved && !terminal(next)) timer = setTimeout(() => void tick(), pollMs)
        else if (allowRematch && next.rules.roomEnabled) timer = setTimeout(() => void tick(), 5000)
      } catch (error) {
        if (controller.signal.aborted) return
        if (retryableLobbyRead(error)) {
          setReadError('Connection interrupted. Reconnecting automatically…')
          timer = setTimeout(() => void tick(), Math.min(8000, 1000 * 2 ** Math.min(++failures,3)))
        } else {
          setSnapshot(null)
          setReadError(lobbyError(error))
        }
      }
    }
    void tick()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [owner, busy, revision, liveRevision, contact, allowRematch])

  async function act(action: LobbyAction, inviteCode?: string, privateVersion?: string) {
    if (!snapshot || readError || mutation.current) return
    const displayed = snapshot
    const controller = new AbortController()
    mutation.current = controller
    read.current?.abort()
    setBusy(true)
    setActionError('')
    try {
      if (!navigator.locks) throw new Error('This browser does not support safe cross-tab Arena actions. Use a current browser on localhost.')
      // Cross-tab serialization. Re-read storage after acquiring the lock.
      await navigator.locks.request(ticketKey(owner), { signal: AbortSignal.any([controller.signal, AbortSignal.timeout(30000)]) }, async () => {
        const signal = AbortSignal.any([controller.signal, AbortSignal.timeout(15000)])
        signal.throwIfAborted()
        const stored = loadTicket(localStorage, owner)
        if (!sameTicket(stored, displayed.saved)) throw new Error('Arena ticket changed in another tab. Refresh and retry.')
        const current = await readLobby(api, stored, signal, contact)
        if (action === 'join' || action === 'private-create' || action === 'private-join') {
          if (current.ticket && current.ticket.state !== 'Waiting') throw new Error('This ticket has already left the queue.')
          if (current.rules.rulesVersion !== displayed.rules.rulesVersion) throw new Error('Arena rules changed. Review them before joining.')
          if (action !== 'join' && (current.saved || !current.rules.privateRoomsEnabled)) throw new Error('Finish the existing request before joining a private room.')
          const id = current.saved?.requestId ?? crypto.randomUUID()
          const parsed = action === 'private-join' ? parseInvitation(inviteCode??'',current.rules) : null
          if (action === 'private-join' && !parsed) throw new Error('Enter a valid room invitation.')
          const code = action === 'private-create' ? id : action === 'private-join' ? parsed!.code : current.saved?.privateRoomCode
          const version = current.saved?.rulesVersion ?? (action==='private-create' ? privateVersion??current.rules.rulesVersion : parsed?.rulesVersion??current.rules.rulesVersion)
          if (!presetFor(current.rules,version)) throw new Error('Selected competition rules are no longer available.')
          const saved = retainTicket(localStorage, owner, version, () => id, code)
          try {
            if (saved.privateRoomCode) await api.privateRoom(saved, signal)
            else await api.enqueue(saved, signal)
          } catch (error) {
            // A definitive private-room refusal means no ticket was created in that transaction.
            // Never clear on network errors, generic 404s, 409s or unknown outcomes.
            if (error instanceof ArenaHttpError && error.code === 'private_room_unavailable' && saved.privateRoomCode !== saved.requestId) {
              localStorage.removeItem(ticketKey(owner))
            }
            throw error
          }
        } else if (action === 'surrender') {
          if (!displayed.match || current.match?.matchId !== displayed.match.matchId || current.match.state !== 'Running' || !current.rules.roomEnabled) throw new Error('This match cannot be surrendered now.')
          if (!current.match.forfeiture) await api.surrender(current.match.matchId,signal)
        } else if (action === 'rematch' || action === 'decline-rematch') {
          if (!allowRematch || !terminal(current) || current.match?.state !== 'Completed' || !current.rules.rematchEnabled || current.match.matchId!==displayed.match?.matchId)
            throw new Error('A completed competition is required for rematch consent.')
          await api.consentRematch(current.match.matchId,action==='rematch',signal)
        } else if (action === 'cancel') {
          if (!stored || (current.ticket?.state !== 'Waiting' && !mayLeave(current))) throw new Error('Only a waiting ticket or an unfunded lobby match can be cancelled.')
          await api.cancel(stored.requestId, signal)
        } else if (action === 'ready' || action === 'unready') {
          const room = current.room
          if (!room || !displayed.room || room.matchId !== displayed.room.matchId || room.version !== displayed.room.version)
            throw new Error('Your ready status changed. Review the room and try again.')
          await api.setReady(room.matchId, action === 'ready', room.version, signal)
        } else if (action === 'start') {
          const room = displayed.room
          // Another player's concurrent click may already have started this match.
          if (current.match?.matchId === room?.matchId && current.match?.state !== 'Waiting') { setSnapshot(current); return }
          if (!room?.startEnabled || !current.room?.startEnabled || !current.room.participants.every(p => p.ready) ||
              room.matchVersion !== current.room.matchVersion || room.firstVersion !== current.room.firstVersion || room.secondVersion !== current.room.secondVersion)
            throw new Error('Room changed or the market is unavailable. Review the room before starting.')
          await api.start(room, signal)
        } else if (action === 'confirm') {
          if (!mayConfirm(current) || !displayed.readiness || !current.readiness || current.readiness.version !== displayed.readiness.version)
            throw new Error('Readiness changed or expired. Review the updated match before confirming.')
          await api.confirm(current.readiness.matchId, displayed.readiness.version, signal)
        } else {
          if (!terminal(current)) throw new Error('Only a verified terminal ticket can be cleared.')
          if (allowRematch && current.rematch?.nextTicket) { setSnapshot(await followRematch(current,signal)); return }
          localStorage.removeItem(ticketKey(owner))
        }
        const updated = await readLobby(api, loadTicket(localStorage, owner), signal, contact)
        signal.throwIfAborted()
        if (updated.saved && !loadTicket(localStorage, owner))
          retainTicket(localStorage, owner, updated.saved.rulesVersion, () => updated.saved!.requestId, updated.saved.privateRoomCode)
        setSnapshot(await followRematch(updated,signal))
      })
    } catch (error) {
      if (!controller.signal.aborted) setActionError(error instanceof ArenaHttpError && error.code === 'private_room_unavailable' ? 'Private room unavailable or expired. Ask your opponent for a new code.' : `${lobbyError(error)} Refresh or retry the same saved request; do not create a replacement ticket.`)
    } finally {
      if (mutation.current === controller) mutation.current = null
      if (!controller.signal.aborted) {
        setBusy(false)
        setRevision(value => value + 1)
      }
    }
  }
  return { snapshot, readError, actionError, busy, reload, act }
}

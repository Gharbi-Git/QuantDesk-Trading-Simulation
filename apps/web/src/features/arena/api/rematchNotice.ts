import { createLobbyApi, loadTicket, readLobby, sameTicket } from './lobbyApi'

// Only inspect the authenticated player's retained ticket. Never create, adopt,
// clear or accept a ticket from a notification read. No presence heartbeat.
export async function readIncomingRematch(
  api: ReturnType<typeof createLobbyApi>,
  storage: Pick<Storage, 'getItem'>,
  owner: string,
  signal: AbortSignal,
): Promise<string | null> {
  const saved = loadTicket(storage, owner)
  if (!saved) return null
  const snapshot = await readLobby(api, saved, signal, false)
  signal.throwIfAborted()
  if (!sameTicket(saved, loadTicket(storage, owner))) return null
  const view = snapshot.rematch
  return snapshot.match?.state === 'Completed' && view?.state === 'Pending' &&
    view.opponentAccepted && !view.yourAccepted ? snapshot.match.matchId : null
}

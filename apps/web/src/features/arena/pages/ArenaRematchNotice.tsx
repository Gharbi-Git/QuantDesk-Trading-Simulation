import { useEffect, useState } from 'react'
import { createLobbyApi, ticketKey } from '../api/lobbyApi'
import { readIncomingRematch } from '../api/rematchNotice'

const api = createLobbyApi()

// Mounted only outside Arena for an authenticated player. Returning to Arena
// delegates consent and ticket recovery to the existing serialized lobby flow.
export function ArenaRematchNotice({ owner, onOpen }: { owner: string; onOpen: () => void }) {
  const [matchId, setMatchId] = useState<string | null>(null)
  useEffect(() => {
    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined
    let pending: AbortController | undefined
    async function tick() {
      pending?.abort()
      clearTimeout(timer)
      const request = new AbortController()
      pending = request
      try {
        const id = await readIncomingRematch(api, localStorage, owner,
          AbortSignal.any([controller.signal, request.signal, AbortSignal.timeout(10000)]))
        if (!controller.signal.aborted && !request.signal.aborted) setMatchId(id)
      } catch {
        if (!controller.signal.aborted && !request.signal.aborted) setMatchId(null)
      } finally {
        if (!controller.signal.aborted && !request.signal.aborted) timer = setTimeout(() => void tick(), 5000)
      }
    }
    const changed = (event: StorageEvent) => {
      if (event.key === ticketKey(owner) || event.key === null) {
        setMatchId(null)
        void tick()
      }
    }
    window.addEventListener('storage', changed)
    void tick()
    return () => {
      controller.abort()
      pending?.abort()
      clearTimeout(timer)
      window.removeEventListener('storage', changed)
    }
  }, [owner])
  if (!matchId) return null
  return <div className="alert" role="status"><strong>Opponent requested a rematch.</strong>{' '}
    <button type="button" className="button button-primary" onClick={onOpen}>Open rematch in Arena</button>
  </div>
}

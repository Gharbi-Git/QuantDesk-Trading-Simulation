import type { ArenaOpponentContact } from '../types/lobby'

export function contactNotice(contact: ArenaOpponentContact | null | undefined, serverNow: string | undefined, stale: boolean) {
  if (stale) return {tone:'neutral',title:'Opponent status unavailable',detail:'Your connection is interrupted. Reconnecting automatically.'}
  if (!contact || !Number.isFinite(Date.parse(serverNow??''))) return {tone:'neutral',title:'Opponent contact unknown',detail:'Waiting for a fresh authenticated contact.'}
  switch(contact.status){
    case 'Recent': return {tone:'good',title:'Opponent recently active',detail:'Authenticated Arena contact received.'}
    case 'Reconnected': return {tone:'good',title:'Opponent reconnected',detail:'Your opponent has resumed contact with the Arena.'}
    case 'Interrupted': {
      const seconds=Math.ceil((Date.parse(contact.graceEndsAtUtc??'')-Date.parse(serverNow??''))/1000)
      if(!Number.isFinite(seconds)||seconds<1||seconds>20)return {tone:'neutral',title:'Opponent contact unknown',detail:'Waiting for a fresh authenticated contact.'}
      return {tone:'warning',title:'Opponent connection interrupted',detail:`No recent contact. Reconnection window: ${seconds}s remaining. Trading continues during this grace window.`}
    }
    case 'Absent': return {tone:'warning',title:'Opponent has not returned',detail:'The reconnection window elapsed. The server will check whether an abandonment decision is eligible.'}
    default: return {tone:'neutral',title:'Opponent contact unknown',detail:'Waiting for a fresh authenticated contact.'}
  }
}

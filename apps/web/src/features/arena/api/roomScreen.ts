import { terminal } from './lobbyApi'
import type { LobbySnapshot } from '../types/lobby'

export type RoomScreen = 'home' | 'search' | 'room' | 'recover' | 'finished' | 'preparing' | 'trading' | 'finalizing'
export function roomScreen(snapshot: LobbySnapshot): RoomScreen {
  if (terminal(snapshot)) return 'finished'
  if (snapshot.match?.state === 'Warmup' || snapshot.match?.state === 'Countdown' || snapshot.match?.state === 'Ready') return 'preparing'
  if (snapshot.match?.state === 'Running') return 'trading'
  if (snapshot.match?.state === 'Finalizing') return 'finalizing'
  if (snapshot.match) return 'room'
  if (snapshot.ticket?.state === 'Waiting') return 'search'
  return snapshot.saved ? 'recover' : 'home'
}

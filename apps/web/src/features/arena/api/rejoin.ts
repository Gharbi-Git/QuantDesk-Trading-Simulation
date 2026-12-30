import type { ArenaMatch } from '../types/lobby'
export type EntryChoice = 'unresolved' | 'entered' | 'new'
export function requiresRejoin(match: ArenaMatch | null | undefined, choice: EntryChoice, monitor: boolean): boolean {
 return !monitor && choice==='unresolved' && !!match && !match.forfeiture && ['Ready','Warmup','Countdown','Running'].includes(match.state)
}
export function forfeitResultTitle(outcome:'Win'|'Loss'|'Draw',forfeiture?:{reason:string;youForfeited:boolean}|null): string {
 if (!forfeiture) return outcome==='Win'?'Victory':outcome==='Loss'?'Defeat':'Draw'
 return forfeiture.youForfeited?'Defeat by forfeiture':'Victory by forfeiture'
}

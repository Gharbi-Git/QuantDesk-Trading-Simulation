export type ArenaState = 'Waiting' | 'Ready' | 'Warmup' | 'Countdown' | 'Running' | 'Finalizing' | 'Completed' | 'Cancelled'
export type ArenaPrivatePreset = { rulesVersion: string; startingCash: number; tradingSeconds: number }
export type ArenaRules = {
  mode: 'PvP'; rulesVersion: string; startingCash: number; currency: string
  warmupSeconds: number; countdownSeconds: number; tradingSeconds: number
  funding: 'IndependentVirtualCapital'; readinessEnabled: boolean; tradingEnabled: boolean; canLeaveUnfundedMatch?: boolean; roomEnabled?: boolean; privateRoomsEnabled?: boolean; rematchEnabled?: boolean; opponentProfilesEnabled?: boolean; maxActiveMatches?: number; privatePresets?: ArenaPrivatePreset[]; searchTimeoutSeconds?: number; roomTimeoutSeconds?: number
}
export type SavedTicket = { requestId: string; rulesVersion: string; privateRoomCode?: string }
export type ArenaTicket = Omit<SavedTicket,'privateRoomCode'> & { privateRoomCode?: string | null } & { state: 'Waiting' | 'Matched' | 'Cancelled'; matchId: string | null; enqueuedAtUtc: string }
export type ArenaParticipant = { slot: number; isYou: boolean; isReady: boolean }
export type ArenaOpponentContact = { status: 'Unknown' | 'Recent' | 'Interrupted' | 'Absent' | 'Reconnected'; lastContactUtc: string | null; graceEndsAtUtc: string | null; reconnectedAtUtc: string | null }
export type ArenaForfeiture = { reason: "Surrender" | "Abandonment"; youForfeited: boolean; decidedAtUtc: string }
export type ArenaMatch = {
  forfeiture?: ArenaForfeiture | null;
  matchId: string; mode: 'PvP'; state: ArenaState; version: string; rulesVersion: string
  startingCash: number; currency: string; tradingSeconds?: number; serverNowUtc?: string; opponentLastContactUtc?: string | null; opponentContact?: ArenaOpponentContact | null; createdAtUtc: string; warmupEndsAtUtc: string | null
  countdownEndsAtUtc: string | null; startedAtUtc: string | null; tradingEndsAtUtc: string | null
  completedAtUtc: string | null; yourSlot: number; yourAccountId: string | null; participants: ArenaParticipant[]
}
export type ArenaReadiness = {
  matchId: string; state: ArenaState; version: string; confirmationDeadlineUtc: string
  yourConfirmed: boolean; participants: (ArenaParticipant & { confirmed: boolean })[]
  warmupEndsAtUtc: string | null; tradingEnabled: false
}
export type ArenaRoom = { matchId: string; version: string; participants: { slot: number; isYou: boolean; displayName: string; ready: boolean }[]; startEnabled: boolean; matchVersion?: string; firstVersion?: string; secondVersion?: string }
export type ArenaRematch = { state:'Available'|'Pending'|'Declined'|'Expired'|'Created'; yourAccepted:boolean; opponentAccepted:boolean; expiresAtUtc:string|null; nextMatchId:string|null; nextTicket:ArenaTicket|null }
export type ArenaVisibility = {shareAvatar:boolean;shareCareer:boolean}
export type ArenaOpponent = {nickname:string;avatarAvailable:boolean;career:{matches:number;wins:number;losses:number;draws:number}|null}
export type LobbySnapshot = { rules: ArenaRules; saved: SavedTicket | null; ticket: ArenaTicket | null; match: ArenaMatch | null; readiness: ArenaReadiness | null; room?: ArenaRoom; rematch?: ArenaRematch }

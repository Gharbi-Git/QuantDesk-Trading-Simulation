// Versioned per-account tutorial acknowledgement. Never controls matchmaking or authorization.
export const guideKey = (owner: string, rulesVersion: string) => `quantdesk.arena.guide.v1:${owner}:${rulesVersion}`
export function guideSeen(storage: Pick<Storage, 'getItem'>, owner: string, rulesVersion: string): boolean {
  try { return storage.getItem(guideKey(owner, rulesVersion)) === 'seen' } catch { return false }
}
export function rememberGuide(storage: Pick<Storage, 'setItem'>, owner: string, rulesVersion: string): void {
  try { storage.setItem(guideKey(owner, rulesVersion), 'seen') } catch { /* tutorial still works for this visit */ }
}
// Presentation only: never starts a match or permits an order.
export function secondsRemaining(deadline: string | null, serverNow: string | undefined, elapsedMs: number): number | null {
  const end = deadline ? Date.parse(deadline) : NaN
  const now = serverNow ? Date.parse(serverNow) : NaN
  if (!Number.isFinite(end) || !Number.isFinite(now) || !Number.isFinite(elapsedMs)) return null
  return Math.max(0, Math.ceil((end - now - Math.max(0, elapsedMs)) / 1000))
}

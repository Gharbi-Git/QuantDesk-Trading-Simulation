export type NavigationPreferences = { workspace: boolean; arena: boolean }
export const navigationDefaults: NavigationPreferences = { workspace: true, arena: false }
export const navigationKey = 'quantdesk:navigation:v2'
export function readNavigation(raw: string | null): NavigationPreferences {
  try {
    const v: unknown = JSON.parse(raw ?? 'null')
    if (v && typeof v === 'object' && 'workspace' in v && 'arena' in v && typeof v.workspace === 'boolean' && typeof v.arena === 'boolean')
      return { workspace: v.workspace, arena: v.arena }
  } catch { /* storage or invalid preference */ }
  return { ...navigationDefaults }
}
export function initialAvatar(firstName?: string | null, displayName?: string | null, username?: string | null): string {
  const text = [firstName, displayName, username].find(x => x?.trim())?.trim() ?? 'Q'
  return (Array.from(text)[0] ?? 'Q').toLocaleUpperCase()
}
export type MatchHistoryEntry = { matchId: string; completedAtUtc: string; outcome: 'Win' | 'Loss' | 'Draw'; forfeitureReason?: 'Surrender' | 'Abandonment' | null; finalEquity: number; returnFraction: number }
export type HistoryPage = { entries: MatchHistoryEntry[]; next: { afterTicks: string; afterMatchId: string } | null }
export function summarizeMatches(entries: MatchHistoryEntry[]) {
  const wins = entries.filter(e => e.outcome === 'Win').length
  const losses = entries.filter(e => e.outcome === 'Loss').length
  const draws = entries.filter(e => e.outcome === 'Draw').length
  let streak = 0
  for (const entry of entries) { if (entry.outcome !== 'Win') break; streak++ }
  return { wins, losses, draws, total: entries.length, winRate: entries.length ? wins / entries.length : null, streak,
    bestReturn: entries.length ? Math.max(...entries.map(e => e.returnFraction)) : null }
}
export function achievements(entries: MatchHistoryEntry[], complete: boolean, hasAccount: boolean | null) {
  const stats = summarizeMatches(entries)
  const state = (earned: boolean) => earned ? 'earned' : complete ? 'locked' : 'unknown'
  return [
    { name: 'Trading passport', description: 'Create your personal virtual portfolio.', state: hasAccount === null ? 'unknown' : hasAccount ? 'earned' : 'locked' },
    { name: 'First duel', description: 'Complete one Arena competition.', state: state(stats.total >= 1) },
    { name: 'First victory', description: 'Win one Arena competition.', state: state(stats.wins >= 1) },
    { name: 'Market contender', description: 'Complete five Arena competitions.', state: state(stats.total >= 5) },
    { name: 'Positive finish', description: 'Finish a competition with positive return.', state: state(entries.some(e => e.returnFraction > 0)) },
    { name: 'Triple streak', description: 'Win three consecutive completed competitions.', state: state(entries.some((e, i) => e.outcome === 'Win' && entries[i + 1]?.outcome === 'Win' && entries[i + 2]?.outcome === 'Win')) },
  ] as const
}
export async function preparePortrait(file: File): Promise<Blob> {
  if (!['image/png', 'image/jpeg', 'image/webp'].includes(file.type) || file.size > 10 * 1024 * 1024 || !file.size)
    throw new Error('Choose a PNG, JPEG or WebP picture under 10 MB.')
  const bitmap = await createImageBitmap(file)
  try {
    if (!bitmap.width || !bitmap.height || bitmap.width * bitmap.height > 25_000_000) throw new Error('Choose a smaller image.')
    const canvas = document.createElement('canvas'); canvas.width = canvas.height = 256
    const ctx = canvas.getContext('2d'); if (!ctx) throw new Error('Image processing is unavailable.')
    const side = Math.min(bitmap.width, bitmap.height)
    ctx.drawImage(bitmap, (bitmap.width - side) / 2, (bitmap.height - side) / 2, side, side, 0, 0, 256, 256)
    const blob = await new Promise<Blob>((resolve, reject) => canvas.toBlob(b => b ? resolve(b) : reject(new Error('Image conversion failed.')), 'image/png'))
    if (blob.size > 384 * 1024) throw new Error('The processed image is too large.')
    return blob
  } finally { bitmap.close() }
}

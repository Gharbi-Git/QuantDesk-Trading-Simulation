import { useEffect, useState } from 'react'
import type { ChangeEvent } from 'react'
import { PlayerProfileEditor } from './PlayerProfileEditor'
import { achievements, initialAvatar, preparePortrait, summarizeMatches } from './productExperience'
import type { HistoryPage, MatchHistoryEntry } from './productExperience'
import { roleLabel } from './roleLabels'
import { ArenaResultStage } from '../features/arena/pages/ArenaMatchStage'

export type ProfileIdentity = { quantDeskUserId: string | null; firstName?: string | null; lastName?: string | null; displayName?: string | null; username: string | null; email: string | null; pseudoPublic?: string | null; role: 'PLAYER' | 'ADMIN' | 'SUPERUSER' | 'NONE'; status?: string; isPlayer: boolean }

export function ProfileAvatar({ user, url, large = false }: { user: ProfileIdentity | null; url: string | null; large?: boolean }) {
  return <span className={`avatar qd-portrait${large ? ' qd-portrait-large' : ''}`} aria-hidden="true">{url ? <img src={url} alt="" /> : initialAvatar(user?.firstName, user?.displayName, user?.username)}</span>
}

export function usePortrait(owner: string | null, revision: number) {
  const [state, setState] = useState<{ owner: string; url: string | null; error: string } | null>(null)
  useEffect(() => {
    if (!owner) { setState(null); return }
    const controller = new AbortController(); let url: string | null = null
    setState(null)
    void (async () => {
      try {
        const r = await fetch('/api/me/avatar', { credentials: 'same-origin', cache: 'no-store', signal: controller.signal })
        if (r.status !== 204 && (!r.ok || !r.headers.get('content-type')?.startsWith('image/png'))) throw new Error('Profile picture unavailable.')
        if (r.status !== 204) { const blob = await r.blob(); if (controller.signal.aborted) return; url = URL.createObjectURL(blob) }
        if (!controller.signal.aborted) setState({ owner, url, error: '' })
      } catch { if (!controller.signal.aborted) setState({ owner, url: null, error: 'Photo service unavailable. Check that the profile migration has been applied.' }) }
    })()
    return () => { controller.abort(); if (url) URL.revokeObjectURL(url) }
  }, [owner, revision])
  return state?.owner === owner ? state : { url: null, error: '' }
}

export function useMatchHistory(owner: string | null, revision: number) {
  const [state, setState] = useState<{ owner: string; entries: MatchHistoryEntry[]; complete: boolean; error: string; loading: boolean } | null>(null)
  useEffect(() => {
    if (!owner) { setState(null); return }
    const ctl = new AbortController()
    setState({ owner, entries: [], complete: false, error: '', loading: true })
    void (async () => {
      const entries: MatchHistoryEntry[] = []; const ids = new Set<string>(); let next: HistoryPage['next'] = null
      try {
        // Bounded scan: up to 500 matches, never call a partial history a lifetime total.
        for (let page = 0; page < 10; page++) {
          const params = new URLSearchParams({ limit: '50' }); if (next) { params.set('afterTicks', next.afterTicks); params.set('afterMatchId', next.afterMatchId) }
          const r = await fetch(`/api/arena/history?${params}`, { credentials: 'same-origin', cache: 'no-store', signal: ctl.signal })
          if (!r.ok) throw new Error(`Competition history unavailable (${r.status}).`)
          const value = await r.json() as HistoryPage
          if (!Array.isArray(value.entries) || value.entries.some(e => !e || typeof e.matchId !== 'string' || ids.has(e.matchId) || !['Win','Loss','Draw'].includes(e.outcome) || !Number.isFinite(e.finalEquity) || !Number.isFinite(e.returnFraction) || !Number.isFinite(Date.parse(e.completedAtUtc)))) throw new Error('Invalid history response.')
          for (const e of value.entries) { if (ids.has(e.matchId)) throw new Error('Duplicate match history.'); ids.add(e.matchId); entries.push(e) }
          next = value.next; if (!next) break
          if (!/^\d+$/.test(next.afterTicks) || typeof next.afterMatchId !== 'string') throw new Error('Invalid history cursor.')
        }
        if (!ctl.signal.aborted) setState({ owner, entries, complete: !next, error: '', loading: false })
      } catch (e) { if (!ctl.signal.aborted) setState({ owner, entries: [], complete: false, error: e instanceof Error ? e.message : 'History unavailable.', loading: false }) }
    })()
    return () => ctl.abort()
  }, [owner, revision])
  return state?.owner === owner ? state : { entries: [] as MatchHistoryEntry[], complete: false, loading: !!owner, error: '' }
}
export type CompetitionHistory = ReturnType<typeof useMatchHistory>
const money = (n: number) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(n)
const percent = (n: number) => `${(n * 100).toFixed(2)}%`

export function CompetitionRecord({ history, hasAccount, compact = false, onArena }: { history: CompetitionHistory; hasAccount: boolean | null; compact?: boolean; onArena: () => void }) {
  const [filter, setFilter] = useState<'All' | 'Win' | 'Loss' | 'Draw'>('All')
  const [page, setPage] = useState(0)
  const [report, setReport] = useState<string | null>(null)
  const stats = summarizeMatches(history.entries)
  const items = achievements(history.entries, history.complete, hasAccount)
  const filtered = history.entries.filter(e => filter === 'All' || e.outcome === filter)
  const lastPage = Math.max(0, Math.ceil(filtered.length / 10) - 1)
  const currentPage = Math.min(page, lastPage)
  return <section className="qd-open-section qd-record" aria-label="Competition record">
    <div className="qd-section-title"><div><span className="eyebrow">COMPETITIVE CAREER</span><h2>Your Arena record</h2><p className="muted">Progress earned in completed competitions. No simulated XP or ranking points.</p></div><button className="button button-primary" type="button" onClick={onArena}>Enter Arena ↗</button></div>
    {history.loading ? <p role="status">Loading your competition history…</p> : history.error ? <p role="alert" className="muted">{history.error}</p> : <>
      <div className="qd-stat-strip">{[['Completed', stats.total], ['Victories', stats.wins], ['Win rate', stats.winRate === null ? '—' : percent(stats.winRate)], ['Current win streak', stats.streak], ['Best return', stats.bestReturn === null ? '—' : percent(stats.bestReturn)]].map(([label, value]) => <div key={label}><span>{label}</span><strong>{value}</strong></div>)}</div>
      {!history.complete && <p className="muted">Statistics cover the latest {history.entries.length} matches only.</p>}
    </>}
    <h3>Milestones</h3><div className="qd-achievements">{items.map((item, i) => <div key={item.name} className="qd-achievement" data-state={item.state}><span className="qd-medal" aria-hidden="true">{item.state === 'earned' ? '✓' : ['◇','⚔','☆','Ⅴ','↗','Ⅲ'][i]}</span><div><strong>{item.name}</strong><small>{item.description}</small></div><span className="qd-achievement-state">{item.state === 'earned' ? 'Earned' : item.state === 'locked' ? 'Not earned' : 'Unverified'}</span></div>)}</div>
    {!history.loading && !history.error && <>
      <div className="qd-section-title"><h3>Recent competitions</h3>{!compact && <label>Result <select value={filter} onChange={e => { setFilter(e.target.value as typeof filter); setPage(0) }}><option>All</option><option>Win</option><option>Loss</option><option>Draw</option></select></label>}</div>
      {filtered.length === 0 ? <p className="muted">{history.entries.length ? 'No matches with this result.' : 'Your completed competitions will appear here.'}</p> : <div className="portfolio-table-scroll"><table className="portfolio-table"><thead><tr><th>Date</th><th>Result</th><th>Final equity</th><th>Return</th><th>Report</th></tr></thead><tbody>{filtered.slice(compact ? 0 : currentPage * 10, compact ? 3 : currentPage * 10 + 10).map(e => <tr key={e.matchId}><td>{new Date(e.completedAtUtc).toLocaleString()}</td><td className={e.outcome === 'Win' ? 'money-positive' : e.outcome === 'Loss' ? 'money-negative' : ''}>{e.outcome === 'Win' ? 'Victory' : e.outcome === 'Loss' ? 'Defeat' : 'Draw'}{e.forfeitureReason?' by forfeiture':''}</td><td>{money(e.finalEquity)}</td><td>{percent(e.returnFraction)}</td><td><button className="button button-secondary" type="button" onClick={() => setReport(e.matchId)}>View report</button></td></tr>)}</tbody></table></div>}
      {!compact && lastPage > 0 && <div className="qd-pagination"><button type="button" className="button button-secondary" disabled={currentPage === 0} onClick={() => setPage(currentPage - 1)}>Previous</button><span>{currentPage + 1} / {lastPage + 1}</span><button type="button" className="button button-secondary" disabled={currentPage === lastPage} onClick={() => setPage(currentPage + 1)}>Next</button></div>}
    </>}
    {report && history.entries.some(e => e.matchId === report) && <section className="qd-open-section" aria-label="Archived match report"><div className="qd-section-title"><h2>Archived competition report</h2><button type="button" className="button button-secondary" onClick={() => setReport(null)}>Close report</button></div><div className="arena-lobby qd-archived-report"><ArenaResultStage key={report} matchId={report}/></div></section>}
  </section>
}

export function ProfileSettings({ user, avatar, avatarError, onAvatarChanged, onProfileChanged, history, hasAccount, onArena, onLogout, signingOut, navPrefs, setNavPref }: {
  user: ProfileIdentity; avatar: string | null; avatarError: string; onAvatarChanged: () => void; onProfileChanged: () => void;
  history: CompetitionHistory; hasAccount: boolean | null; onArena: () => void; onLogout: () => void; signingOut: boolean;
  navPrefs: { workspace: boolean; arena: boolean }; setNavPref: (scope: 'workspace' | 'arena', value: boolean) => void;
}) {
  const [tab, setTab] = useState('Profile')
  const [photo, setPhoto] = useState<Blob | null>(null)
  const [preview, setPreview] = useState<string | null>(null)
  const [busy, setBusy] = useState(false)
  const [message, setMessage] = useState('')
  useEffect(() => { if (!photo) { setPreview(null); return }; const url = URL.createObjectURL(photo); setPreview(url); return () => URL.revokeObjectURL(url) }, [photo])
  async function choose(e: ChangeEvent<HTMLInputElement>) {
    const f = e.currentTarget.files?.[0]; e.currentTarget.value = ''; if (!f) return
    setMessage(''); setPhoto(null); setBusy(true)
    try { setPhoto(await preparePortrait(f)) } catch (err) { setMessage(err instanceof Error ? err.message : 'Could not open picture.') } finally { setBusy(false) }
  }
  async function save(remove: boolean) {
    if (busy || (!remove && !photo)) return
    setBusy(true); setMessage('')
    try {
      const tokenResponse = await fetch('/api/auth/csrf', { credentials: 'same-origin', cache: 'no-store' })
      if (!tokenResponse.ok) throw new Error('Your session is unavailable.')
      const { csrfToken } = await tokenResponse.json() as { csrfToken?: string }; if (!csrfToken) throw new Error('Your session token is unavailable.')
      const r = await fetch('/api/me/avatar', { method: remove ? 'DELETE' : 'PUT', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': csrfToken, ...(!remove ? { 'Content-Type': 'image/png' } : {}) }, body: remove ? undefined : photo })
      if (!r.ok) throw new Error(`Photo could not be saved (${r.status}).`)
      setPhoto(null); setMessage(remove ? 'Profile picture removed.' : 'Profile picture updated.'); onAvatarChanged()
    } catch (err) { setMessage(err instanceof Error ? err.message : 'Photo update failed.') } finally { setBusy(false) }
  }
  const tabs = ['Profile', 'Security', 'Preferences', ...(user.isPlayer ? ['Achievements'] : [])]
  return <div className="qd-settings">
    <section className="qd-profile-heading"><ProfileAvatar user={user} url={avatar} large/><div><span className="eyebrow">YOUR QUANTDESK IDENTITY</span><h2>{user.displayName || user.username || 'Member'}</h2><p className="muted">{user.pseudoPublic ? `@${user.pseudoPublic}` : user.username} · {roleLabel(user.role)} · {user.status ?? 'ACTIVE'}</p></div></section>
    <div className="qd-settings-layout"><nav aria-label="Profile settings" className="qd-settings-nav">{tabs.map(t => <button type="button" key={t} aria-current={tab === t ? 'page' : undefined} onClick={() => setTab(t)}>{t}<span aria-hidden="true">›</span></button>)}</nav>
    <div className="qd-settings-body">
      {tab === 'Profile' && <><section className="qd-open-section"><h2>Profile picture</h2><p className="muted">Your photo is saved to your QuantDesk account. Without a photo, your first initial is used.</p><div className="qd-avatar-edit"><ProfileAvatar user={user} url={preview || avatar} large/><div><label className="qd-upload">Choose picture<input type="file" accept="image/png,image/jpeg,image/webp" disabled={busy} onChange={e => void choose(e)}/></label><p className="muted">PNG, JPEG or WebP · up to 10 MB · center-cropped to a square.</p><div className="qd-actions"><button className="button button-primary" type="button" disabled={!photo || busy} onClick={() => void save(false)}>Save photo</button>{photo && <button type="button" className="button button-secondary" disabled={busy} onClick={() => setPhoto(null)}>Discard preview</button>}{avatar && <button className="button button-secondary" type="button" disabled={busy} onClick={() => void save(true)}>Remove photo</button>}</div></div></div>{avatarError && <p role="alert">{avatarError}</p>}{message && <p role="status">{message}</p>}</section>
      <section className="qd-open-section"><div className="qd-section-title"><div><h2>Personal information</h2><p className="muted">Identity details are managed by your secure account provider.</p></div><a className="button button-secondary" href="/auth/account" target="_blank" rel="noopener noreferrer">Manage personal details ↗</a></div><dl className="qd-details"><div><dt>First name</dt><dd>{user.firstName || 'Not provided'}</dd></div><div><dt>Last name</dt><dd>{user.lastName || 'Not provided'}</dd></div><div><dt>Username</dt><dd>{user.username || '—'}</dd></div><div><dt>Email address</dt><dd>{user.email || 'Not provided'}</dd></div><div><dt>Account role</dt><dd>{roleLabel(user.role)}</dd></div></dl><p className="muted">After editing your name or email in the identity provider, sign out and sign in again to refresh the session.</p></section>
      {user.isPlayer && <section className="qd-open-section"><h2>Public identity</h2><p className="muted">This is the nickname opponents see in the Arena. Your email is never displayed to opponents.</p><PlayerProfileEditor pseudoPublic={user.pseudoPublic ?? null} onSaved={onProfileChanged}/></section>}</>}
      {tab === 'Security' && <><section className="qd-open-section"><h2>Account security</h2><p className="muted">Passwords, connected accounts, two-factor authentication and active sessions are managed by Keycloak, not the trading application.</p><div className="qd-setting-row"><div><strong>Password & sign-in</strong><p>Change your password and manage your authentication methods.</p></div><a className="button button-secondary" href="/auth/account" target="_blank" rel="noopener noreferrer">Open security settings ↗</a></div><div className="qd-setting-row"><div><strong>Connected identities & devices</strong><p>Review linked identity providers and active sessions in the account console.</p></div><a className="button button-secondary" href="/auth/account" target="_blank" rel="noopener noreferrer">Manage account ↗</a></div></section><section className="qd-open-section"><h2>Session</h2><div className="qd-setting-row"><div><strong>Sign out of QuantDesk</strong><p>Active Arena matches continue on the server after sign-out.</p></div><button type="button" className="button button-secondary" disabled={signingOut} onClick={onLogout}>Sign out</button></div></section></>}
      {tab === 'Preferences' && <section className="qd-open-section"><h2>Workspace preferences</h2><p className="muted">Saved in this browser. Arena chart and panel settings remain separate.</p>{(['workspace','arena'] as const).map(scope => <label className="qd-setting-row" key={scope}><div><strong>{scope === 'arena' ? 'Arena navigation' : 'Main navigation'}</strong><p>Show the sidebar in this workspace.</p></div><input type="checkbox" checked={navPrefs[scope]} onChange={e => setNavPref(scope, e.target.checked)}/></label>)}<button type="button" className="button button-secondary" onClick={() => { setNavPref('workspace',true); setNavPref('arena',false) }}>Reset navigation preferences</button></section>}
      {tab === 'Achievements' && user.isPlayer && <CompetitionRecord history={history} hasAccount={hasAccount} onArena={onArena}/>}
    </div></div>
  </div>
}

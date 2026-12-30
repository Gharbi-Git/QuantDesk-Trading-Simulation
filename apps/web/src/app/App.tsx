import './styles/identity-upgrade.css'
import './styles/quantdesk-luxury.css'
import './styles/quantdesk-hero.css'
import './styles/product-experience.css'
import { lazy, Suspense, useEffect, useState } from 'react'
import type { ChangeEvent } from 'react'
import { HubConnectionBuilder } from '@microsoft/signalr'
import { productName } from './config'
import { PortfolioInsights } from './PortfolioInsights'
import { PortfolioIntelligence } from '../features/intelligence/PortfolioIntelligence'
import { IdentityAdministration } from './IdentityAdministration'
import { ProfileAvatar, ProfileSettings, usePortrait, useMatchHistory } from './PlayerExperience'
import { readNavigation, navigationKey, navigationDefaults } from './productExperience'
import type { NavigationPreferences } from './productExperience'
import { SimulationDesk } from '../features/simulation/SimulationDesk'
import { MarketOverview } from '../features/markets/MarketOverview'
import { EducationCenter } from '../features/education/EducationCenter'
import { FinancialHelp } from '../features/education/FinancialHelp'
import { ArenaLobby } from '../features/arena/pages/ArenaLobby'
import { ArenaSocialCenter } from '../features/arena/pages/ArenaSocialCenter'
import { roleLabel } from './roleLabels'
import type { PortfolioValuation, BalanceHistory, SettledTrade } from './PortfolioInsights'

const MarketDataPage = lazy(() => import('../features/market-data/MarketDataPage'))
const ResearchStudioPage = lazy(
  () => import('../features/strategies/pages/ResearchStudioPage'),
)

type Module = {
  code: string
  name: string
  owner: string
}

type User = {
  authenticated: boolean
  username: string | null
  email: string | null
  quantDeskUserId: string | null
  isPlayer: boolean
  isAdmin: boolean
  isSuperuser: boolean
  role: 'PLAYER' | 'ADMIN' | 'SUPERUSER' | 'NONE'
  firstName?: string | null
  lastName?: string | null
  displayName?: string | null
  status?: string
  pseudoPublic?: string | null
}

type TradingAccount = {
  id: string
  accountType: string
  currency: string
  cashBalance: number
  createdAtUtc?: string
}

type CashJournalRow = {
  id: string
  compteTradingId: string
  amount: number
  eventKey: string
  createdAtUtc: string
}

type SessionStatus = 'loading' | 'authenticated' | 'anonymous' | 'error'
type AccountStatus = 'idle' | 'loading' | 'ready' | 'error' | 'forbidden'
type View = 'overview' | 'simulation' | 'portfolio' | 'intelligence' | 'arena' | 'market-data' | 'research' | 'profile' | 'education' | 'modules' | 'administration'
type LiveStatus = 'Offline' | 'Connecting' | 'Connected' | 'Reconnecting' | 'Connection failed' | 'Access limited' | 'Administration mode'

const navigation: { id: View; label: string; symbol: string }[] = [
  { id: 'overview', label: 'Markets', symbol: '◫' },
  { id: 'simulation', label: 'Simulation', symbol: '▥' },
  { id: 'portfolio', label: 'My portfolio', symbol: '▤' },
  { id: 'intelligence', label: 'Portfolio Intelligence', symbol: 'Σ' },
  { id: 'arena', label: 'Arena', symbol: '⚔' },
  { id: 'market-data', label: 'Market Data', symbol: '↗' },
  { id: 'research', label: 'Research Studio', symbol: '</>' },
  { id: 'profile', label: 'My profile', symbol: '◉' },
  { id: 'education', label: 'Education Center', symbol: '▧' },
  { id: 'modules', label: 'Modules', symbol: '▦' },
  { id: 'administration', label: 'Administration', symbol: '⚙' },
]


function formatMoney(amount: number, currency: string): string {
  try {
    return new Intl.NumberFormat('en-US', {
      style: 'currency',
      currency,
      minimumFractionDigits: 2,
      maximumFractionDigits: 2,
    }).format(amount)
  } catch {
    return `${amount.toFixed(2)} ${currency}`
  }
}

function formatDate(value?: string): string {
  if (!value) return 'Not available'
  const date = new Date(value)
  return Number.isNaN(date.getTime()) ? 'Not available' : date.toLocaleDateString()
}

function readViewFromHash(): View {
  const raw = window.location.hash.replace(/^#/, '')
  if (raw.startsWith('education/')) return 'education'
  if (raw.startsWith('simulation/')) return 'simulation'
  return navigation.some((item) => item.id === raw) ? raw as View : 'overview'
}

function NavigationIcon({ view }: { view: View }) {
  const common = { width: 20, height: 20, viewBox: '0 0 24 24', fill: 'none', stroke: 'currentColor', strokeWidth: 1.75, strokeLinecap: 'round' as const, strokeLinejoin: 'round' as const, 'aria-hidden': true as const }
  if (view === 'research') return (
    <svg {...common}>
      <path d="m8 6-6 6 6 6" />
      <path d="m16 6 6 6-6 6" />
      <path d="m14 4-4 16" />
    </svg>
  )
  if (view === 'overview') return <svg {...common}><rect x="3" y="3" width="7" height="8" rx="1.5" /><rect x="14" y="3" width="7" height="5" rx="1.5" /><rect x="14" y="12" width="7" height="9" rx="1.5" /><rect x="3" y="15" width="7" height="6" rx="1.5" /></svg>
  if (view === 'simulation') return <svg {...common}><path d="M3 19V5m0 14h18M6 12h4m-2-5v11m5-9h4m-2-5v11m3-2h3m-1.5-4v9"/></svg>
  if (view === 'market-data') return <svg {...common}><path d="M3 19h18M5 14l4-5 4 3 6-7M15 5h4v4" /></svg>
  if (view === 'portfolio') return <svg {...common}><path d="M3 18V5m0 13h18M6.5 14l4-4 3 2.5 5-7" /><path d="M15.5 5.5h3v3" /></svg>
  if (view === 'arena') return <svg {...common}><path d="M4 3l13 13M20 3L7 16M4 14l6 6m4-6 6 6M5 19l-2 2m16-2 2 2" /></svg>
  if (view === 'intelligence') return <svg {...common}><path d="M5 5h14l-7 7 7 7H5l7-7z"/></svg>
  if (view === 'profile') return <svg {...common}><circle cx="12" cy="8" r="3.5" /><path d="M5 20c.2-4.2 3-6 7-6s6.8 1.8 7 6" /></svg>
  if (view === 'education') return <svg {...common}><path d="M12 5v15M3 4c4-1 7 0 9 2 2-2 5-3 9-2v15c-4-1-7 0-9 2-2-2-5-3-9-2z"/></svg>
  if (view === 'modules') return <svg {...common}><rect x="3" y="3" width="7" height="7" rx="1.3" /><rect x="14" y="3" width="7" height="7" rx="1.3" /><rect x="3" y="14" width="7" height="7" rx="1.3" /><rect x="14" y="14" width="7" height="7" rx="1.3" /></svg>
  return <svg {...common}><path d="M12 2.5 20 6v5.5c0 4.5-2.9 7.6-8 10-5.1-2.4-8-5.5-8-10V6z" /><path d="m9 12 2 2 4-4" /></svg>
}

export function App() {
  const [view, setView] = useState<View>(readViewFromHash)
  const [navPrefs, setNavPrefs] = useState<NavigationPreferences>(() => {
    try { return readNavigation(localStorage.getItem(navigationKey)) } catch { return { ...navigationDefaults } }
  })
  const navScope = view === 'arena' ? 'arena' : 'workspace'
  const sidebarExpanded = navPrefs[navScope]
  function setNavPref(scope: keyof NavigationPreferences, value: boolean) {
    setNavPrefs(prev => ({ ...prev, [scope]: value }))
  }
  useEffect(() => { try { localStorage.setItem(navigationKey, JSON.stringify(navPrefs)) } catch { /* browser preference only */ } }, [navPrefs])
  const [moduleSearch, setModuleSearch] = useState('')
  const [positionSearch, setPositionSearch] = useState('')
  const [avatarRevision, setAvatarRevision] = useState(0)
  useEffect(() => {
    const handle = () => setView(readViewFromHash())
    window.addEventListener('hashchange', handle)
    return () => window.removeEventListener('hashchange', handle)
  }, [])
  function navigate(next: View) {
    if (view === 'arena' && next === 'education') { window.open('./#education', '_blank', 'noopener,noreferrer'); return }
    window.location.hash = next
    setView(next)
  }

  const [refreshKey, setRefreshKey] = useState(0)
  const [sessionStatus, setSessionStatus] = useState<SessionStatus>('loading')
  const [user, setUser] = useState<User | null>(null)
  const [sessionError, setSessionError] = useState('')
  const [suspendedNotice, setSuspendedNotice] = useState(
    () => new URLSearchParams(window.location.search).get('authNotice') === 'suspended',
  )
  const [actionError, setActionError] = useState('')
  const [signingOut, setSigningOut] = useState(false)

  const [modules, setModules] = useState<Module[]>([])
  const [modulesError, setModulesError] = useState('')
  const [modulesLoading, setModulesLoading] = useState(true)

  const [accounts, setAccounts] = useState<TradingAccount[]>([])
  const [accountStatus, setAccountStatus] = useState<AccountStatus>('idle')
  const [accountError, setAccountError] = useState('')
  const [accountMessage, setAccountMessage] = useState('')
  const [creatingAccount, setCreatingAccount] = useState(false)
  const [accountsRevision, setAccountsRevision] = useState(0)
  const [arenaRevision, setArenaRevision] = useState(0)
  const [selectedAccountId, setSelectedAccountId] = useState<string | null>(null)

  const [cashJournal, setCashJournal] = useState<CashJournalRow[]>([])
  const [journalStatus, setJournalStatus] = useState<AccountStatus>('idle')
  const [journalError, setJournalError] = useState('')
  const [valuation, setValuation] = useState<PortfolioValuation | null>(null)
  const [balanceHistory, setBalanceHistory] = useState<BalanceHistory | null>(null)
  const [recentTrades, setRecentTrades] = useState<SettledTrade[]>([])
  const [insightsStatus, setInsightsStatus] = useState<AccountStatus>('idle')
  const [insightsError, setInsightsError] = useState('')
  const [liveRetryKey, setLiveRetryKey] = useState(0)

  const [liveStatus, setLiveStatus] = useState<LiveStatus>('Offline')
  const [, setLatestNotification] = useState<string | null>(null)

  useEffect(() => {
    const controller = new AbortController()
    setSessionStatus('loading')
    setSessionError('')

    void fetch('/api/me', {
      credentials: 'same-origin',
      signal: controller.signal,
    })
      .then(async (response) => {
        if (response.status === 401) {
          // A revoked session is still unauthenticated. Ask the API whether to show
          // a short-lived suspension notice instead of the generic guest message.
          try {
            const noticeResponse = await fetch('/api/auth/session-notice', {
              credentials: 'same-origin', signal: controller.signal,
            })
            if (noticeResponse.ok) {
              const notice = (await noticeResponse.json()) as { suspended?: boolean }
              if (!controller.signal.aborted && notice.suspended) setSuspendedNotice(true)
            }
          } catch {
            // The notice is informational; never restore access on fetch failure.
          }
          if (!controller.signal.aborted) {
            setUser(null)
            setSessionStatus('anonymous')
          }
          return
        }
        if (!response.ok) throw new Error(`HTTP ${response.status}`)
        const identity = (await response.json()) as User
        if (!identity.authenticated || !identity.quantDeskUserId) {
          throw new Error('The authenticated identity is incomplete.')
        }
        if (!controller.signal.aborted) {
          setUser(identity)
          setSuspendedNotice(false)
          setSessionStatus('authenticated')
        }
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) {
          setUser(null)
          setSessionError(String(error))
          setSessionStatus('error')
        }
      })

    return () => controller.abort()
  }, [refreshKey])

  useEffect(() => {
    const controller = new AbortController()
    setModulesLoading(true)
    setModulesError('')

    void fetch('/api/meta/modules', { credentials: 'same-origin', signal: controller.signal })
      .then(async (response) => {
        if (!response.ok) throw new Error(`HTTP ${response.status}`)
        return (await response.json()) as Module[]
      })
      .then((items) => {
        if (!controller.signal.aborted) setModules(items)
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) setModulesError(String(error))
      })
      .finally(() => {
        if (!controller.signal.aborted) setModulesLoading(false)
      })

    return () => controller.abort()
  }, [refreshKey])

  useEffect(() => {
    if (sessionStatus !== 'authenticated' || !user?.quantDeskUserId) {
      setAccounts([])
      setAccountStatus('idle')
      return
    }
    if (!user.isPlayer) {
      setAccounts([])
      setAccountStatus('forbidden')
      setAccountError(user?.isAdmin ? 'Admin and Session Organizer accounts use the Administration workspace; only Players own trading accounts.' : 'Your account needs the Player role. Please sign out and contact support if it persists.')
      return
    }

    const controller = new AbortController()
    setAccountStatus('loading')
    setAccountError('')

    void fetch('/api/accounts', { credentials: 'same-origin', signal: controller.signal })
      .then(async (response) => {
        if (response.status === 403) {
          throw new Error('Player permission denied (HTTP 403). Sign out and sign back in to refresh Keycloak roles.')
        }
        if (!response.ok) throw new Error(`HTTP ${response.status}`)
        const data: unknown = await response.json()
        if (!Array.isArray(data)) throw new Error('Invalid accounts response')
        return data as TradingAccount[]
      })
      .then((items) => {
        if (!controller.signal.aborted) {
          setAccounts(items.filter(item => item.accountType === 'Personal'))
          setAccountStatus('ready')
        }
      })
      .catch((error: unknown) => {
        if (!controller.signal.aborted) {
          const message = String(error)
          if (message.includes('HTTP 403')) setAccounts([])
          setAccountError(message)
          setAccountStatus(message.includes('HTTP 403') ? 'forbidden' : 'error')
        }
      })

    return () => controller.abort()
  }, [sessionStatus, user?.quantDeskUserId, user?.isPlayer, refreshKey, accountsRevision])

  const personalAccountId = accounts.find((a) => a.id === selectedAccountId)?.id
    ?? accounts.find((a) => a.accountType === 'Personal')?.id
    ?? accounts[0]?.id ?? null

  useEffect(() => {
    if (sessionStatus !== 'authenticated' || !personalAccountId) {
      setCashJournal([])
      setJournalStatus('idle')
      return
    }

    const controller = new AbortController()
    setCashJournal([])
    setJournalStatus('loading')
    setJournalError('')

    const loadJournal = async () => {
      try {
        const response = await fetch(`/api/accounts/${encodeURIComponent(personalAccountId)}/journal`, {
          credentials: 'same-origin', signal: controller.signal,
        })
        if (!response.ok) throw new Error(`Cash journal API: HTTP ${response.status}`)
        const body: unknown = await response.json()
        if (!Array.isArray(body)) throw new Error('Invalid cash journal response')
        if (!controller.signal.aborted) {
          setCashJournal(body as CashJournalRow[])
          setJournalStatus('ready')
        }
      } catch (error: unknown) {
        if (!controller.signal.aborted) {
          setJournalError(String(error))
          setJournalStatus('error')
        }
      }
    }

    void loadJournal()
    return () => controller.abort()
  }, [sessionStatus, personalAccountId, refreshKey, accountsRevision])

  useEffect(() => {
    if (sessionStatus !== 'authenticated' || !personalAccountId) {
      setValuation(null)
      setBalanceHistory(null)
      setRecentTrades([])
      setInsightsStatus('idle')
      setInsightsError('')
      return
    }
    const controller = new AbortController()
    setValuation(null)
    setBalanceHistory(null)
    setRecentTrades([])
    setInsightsError('')
    setInsightsStatus('loading')

    const load = async () => {
      const base = `/api/accounts/${encodeURIComponent(personalAccountId)}`
      try {
        const urls = [`${base}/valuation`, `${base}/balance-history`, `${base}/trades`]
        const responses = await Promise.all(urls.map((url) => fetch(url, {
          credentials: 'same-origin', signal: controller.signal,
        })))
        for (let i = 0; i < responses.length; i++) {
          if (!responses[i].ok) throw new Error(`${urls[i]}: HTTP ${responses[i].status}`)
        }
        const [summary, history, trades] = await Promise.all(responses.map((r) => r.json()))
        if (!Array.isArray(trades) || !Array.isArray(history.history) || !Array.isArray(summary.positions) || summary.accountId !== personalAccountId ||
          !Number.isFinite(summary.availableCash) || !Number.isFinite(summary.reservedCash) ||
          summary.positions.some((p: PortfolioValuation['positions'][number]) => !Number.isFinite(p.availableShares) || !Number.isFinite(p.reservedShares))) {
          throw new Error('Unexpected portfolio analytics API response')
        }
        if (!controller.signal.aborted) {
          setValuation(summary as PortfolioValuation)
          setBalanceHistory(history as BalanceHistory)
          setRecentTrades(trades as SettledTrade[])
          setInsightsStatus('ready')
        }
      } catch (error: unknown) {
        if (!controller.signal.aborted) {
          setInsightsStatus('error')
          setInsightsError(String(error))
        }
      }
    }
    void load()
    return () => controller.abort()
  }, [sessionStatus, personalAccountId, refreshKey, accountsRevision])

  useEffect(() => {
    if (sessionStatus !== 'authenticated') {
      setLiveStatus('Offline')
      setLatestNotification(null)
      return
    }
    if (!user?.isPlayer) {
      // Not a network outage: the hub explicitly requires PLAYER authorization.
      setLiveStatus(user?.isAdmin ? 'Administration mode' : 'Access limited')
      return
    }

    let active = true
    const connection = new HubConnectionBuilder()
      .withUrl('/hubs/player', { withCredentials: true })
      .withAutomaticReconnect()
      .build()

    connection.on('ArenaChanged', () => { if (active) setArenaRevision(value => value + 1) })
    connection.on('PlayerNotification', (message: string) => {
      if (active) {
        setLatestNotification(message)
        setAccountsRevision((value) => value + 1)
      }
    })
    connection.onreconnecting(() => {
      if (active) setLiveStatus('Reconnecting')
    })
    connection.onreconnected(() => {
      if (active) {
        setLiveStatus('Connected')
        setArenaRevision(value => value + 1)
        // Refresh server state: messages may have been missed while offline.
        setAccountsRevision((value) => value + 1)
      }
    })
    connection.onclose(() => {
      if (active) setLiveStatus('Offline')
    })

    setLiveStatus('Connecting')
    void connection.start()
      .then(async () => {
        if (!active) {
          await connection.stop()
          return
        }
        const reply = await connection.invoke<string>('Ping')
        if (active) setLiveStatus(reply === 'pong' ? 'Connected' : 'Connection failed')
      })
      .catch((error: unknown) => {
        if (active) {
          console.error('SignalR connection failed:', error)
          setLiveStatus('Connection failed')
        }
      })

    return () => {
      active = false
      void connection.stop().catch(() => {})
    }
  }, [sessionStatus, user?.quantDeskUserId, user?.isPlayer, liveRetryKey])

  function refresh() {
    setActionError('')
    setAccountMessage('')
    setRefreshKey((value) => value + 1)
  }

  async function createPersonalAccount() {
    if (sessionStatus !== 'authenticated' || !user?.isPlayer || creatingAccount) return
    setCreatingAccount(true)
    setActionError('')
    setAccountMessage('')
    try {
      const csrfResponse = await fetch('/api/auth/csrf', { credentials: 'same-origin' })
      if (!csrfResponse.ok) throw new Error(`CSRF request failed: HTTP ${csrfResponse.status}`)
      const csrfData = (await csrfResponse.json()) as { csrfToken?: string }
      if (!csrfData.csrfToken) throw new Error('Missing CSRF token')

      const response = await fetch('/api/accounts/personal', {
        method: 'POST',
        credentials: 'same-origin',
        headers: { 'X-CSRF-TOKEN': csrfData.csrfToken },
      })
      if (!response.ok) throw new Error(`Account creation failed: HTTP ${response.status}`)

      setAccountMessage(response.status === 201
        ? 'Your virtual personal account was created successfully.'
        : 'Your personal account is ready.')
      setAccountsRevision((value) => value + 1)
    } catch (error: unknown) {
      setActionError(String(error))
    } finally {
      setCreatingAccount(false)
    }
  }

  async function logout() {
    setSigningOut(true)
    setActionError('')
    try {
      const response = await fetch('/api/auth/csrf', { credentials: 'same-origin' })
      if (!response.ok) throw new Error(`CSRF request failed: HTTP ${response.status}`)
      const data = (await response.json()) as { csrfToken?: string }
      if (!data.csrfToken) throw new Error('CSRF token is missing')

      // A real form navigation allows the OIDC logout redirect to complete.
      const form = document.createElement('form')
      form.method = 'POST'
      form.action = '/auth/logout'
      form.hidden = true
      const token = document.createElement('input')
      token.type = 'hidden'
      token.name = '__RequestVerificationToken'
      token.value = data.csrfToken
      form.appendChild(token)
      document.body.appendChild(form)
      form.submit()
    } catch (error: unknown) {
      setActionError(String(error))
      setSigningOut(false)
    }
  }

  const signedInOwner = sessionStatus === 'authenticated' ? user?.quantDeskUserId ?? null : null
  const portrait = usePortrait(signedInOwner, avatarRevision + refreshKey)
  const competitionHistory = useMatchHistory(user?.isPlayer && view === 'profile' ? signedInOwner : null, refreshKey)
  const personalAccount = accounts.find((account) => account.id === personalAccountId) ?? null
  const currentValuation = valuation?.accountId === personalAccountId ? valuation : null
  const positionCurrency = personalAccount?.currency ?? 'USD'
  const isAuthenticated = sessionStatus === 'authenticated'
  const accountPanel = (
    <section className="identity-panel" aria-label="Selected trading account">
      <div>
        <span className="eyebrow">YOUR ACCOUNT</span>
        <h2>Trading account</h2>
        <p>Each account has its own cash ledger and stock positions. Review your funds, holdings and account performance in one place.</p>
        {isAuthenticated && accounts.length > 0 && (
          <label className="account-select-field">
            <span>ACTIVE ACCOUNT</span>
            <select aria-label="Active trading account" value={personalAccountId ?? ''}
              onChange={(event: ChangeEvent<HTMLSelectElement>) => setSelectedAccountId(event.target.value)}>
              {accounts.map((account) => <option key={account.id} value={account.id}>
                {account.accountType} · {account.currency} · {account.id.slice(0, 8)}
              </option>)}
            </select>
          </label>
        )}
        {accountMessage && <p role="status">{accountMessage}</p>}
      </div>
      <div className="identity-details">
        {!isAuthenticated ? (
          <p>Sign in to view or create your virtual trading account.</p>
        ) : accountStatus === 'loading' ? (
          <p role="status">Loading your account...</p>
        ) : accountStatus === 'forbidden' ? (
          <div className="alert alert-error" role="alert">
            <strong>{user?.isAdmin ? 'Administration account' : 'Trading access unavailable'}</strong>
            <p>{accountError}</p>
          </div>
        ) : accountStatus === 'error' ? (
          <div className="alert alert-error" role="alert">Unable to load account: {accountError}</div>
        ) : personalAccount ? (
          <>
            <div><span>Cash balance</span><strong>{formatMoney(personalAccount.cashBalance, personalAccount.currency)}</strong></div>
            <div><span>Account type</span><strong>{personalAccount.accountType}</strong></div>
            <div><span>Currency</span><strong>{personalAccount.currency}</strong></div>
            <div><span>Created</span><strong>{formatDate(personalAccount.createdAtUtc)}</strong></div>
            <details className="account-reference"><summary>Account reference</summary><code>{personalAccount.id}</code></details>
          </>
        ) : (
          <>
            <p>You don't have a trading account yet. Create a personal account to start with virtual funding.</p>
            <button type="button" className="button button-primary"
              onClick={() => void createPersonalAccount()} disabled={creatingAccount}>
              {creatingAccount ? 'Creating account...' : 'Create virtual trading account'}
            </button>
          </>
        )}
      </div>
    </section>
  )

  if (view === 'research' && isAuthenticated && user?.isPlayer) {
    return (
      <Suspense fallback={<div role="status">Loading Research Studio...</div>}>
        <ResearchStudioPage
          key={user.quantDeskUserId ?? 'local-research'}
          ownerId={user.quantDeskUserId}
          onExit={() => navigate('overview')}
        />
      </Suspense>
    )
  }

  return (
    <div className={`app-shell luxury-shell qd-product-shell ${sidebarExpanded ? 'sidebar-expanded' : 'qd-sidebar-hidden'}${view === 'arena' && !sidebarExpanded ? ' arena-focus-shell' : ''}`}>
      <aside id="qd-main-navigation" className="sidebar" aria-label="Main sidebar" hidden={!sidebarExpanded}>
        <div className="sidebar-brand-row">
          <div className="brand">
            <div className="brand-icon"><img className="qd-brand-globe" src="/quantdesk-globe-gold.png" alt="" draggable={false} /></div>
            <div className="brand-copy"><strong>{productName}</strong><small>FINANCIAL INTELLIGENCE</small></div>
          </div>
          <button type="button" className="sidebar-toggle" aria-label="Close navigation"
            aria-expanded={sidebarExpanded} aria-controls="qd-main-navigation" title="Close navigation"
            onClick={() => { setNavPref(navScope, false); requestAnimationFrame(() => document.getElementById('qd-open-navigation')?.focus()) }}>
            <svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true">
              {sidebarExpanded ? <path d="m14.5 6-6 6 6 6" strokeLinecap="round" strokeLinejoin="round" /> : <path d="m9.5 6 6 6-6 6" strokeLinecap="round" strokeLinejoin="round" />}
            </svg>
          </button>
        </div>
        <div className="sidebar-section-label">WORKSPACE</div>
        <nav className="navigation" aria-label="Main navigation">
          {navigation.filter(item => {
            if (item.id === 'administration') return user?.isAdmin
            if (item.id === 'arena' || item.id === 'simulation' || item.id === 'research' || item.id === 'market-data') {
              return isAuthenticated && user?.isPlayer
            }
            return true
          }).map((item) => (
            <button key={item.id} type="button"
              className={view === item.id ? 'nav-item active' : 'nav-item'}
                title={sidebarExpanded ? undefined : item.label}
              aria-current={view === item.id ? 'page' : undefined}
              onClick={() => { navigate(item.id); if (window.matchMedia('(max-width: 760px)').matches) setNavPref(item.id === 'arena' ? 'arena' : 'workspace', false) }}>
              <span className="nav-symbol"><NavigationIcon view={item.id} /></span><span className="nav-label">{item.label}</span>
            </button>
          ))}
        </nav>
        <div className="sidebar-bottom">
          <div className="environment-label"><span className="status-dot" />Simulation mode</div>
          <small>Virtual funds only · No live trading</small>
        </div>
      </aside>

      {!sidebarExpanded && <button id="qd-open-navigation" type="button" className="qd-nav-edge" aria-label="Open navigation" title="Open navigation" aria-controls="qd-main-navigation" aria-expanded={false} onClick={() => { setNavPref(navScope, true); requestAnimationFrame(() => document.querySelector<HTMLButtonElement>('#qd-main-navigation .sidebar-toggle')?.focus()) }}><svg width="18" height="18" viewBox="0 0 24 24" fill="none" stroke="currentColor" strokeWidth="1.8" aria-hidden="true"><path d="m9 5 7 7-7 7" strokeLinecap="round" strokeLinejoin="round"/></svg></button>}
      {sidebarExpanded && <button className="qd-nav-backdrop" type="button" aria-label="Close navigation overlay" onClick={() => setNavPref(navScope,false)}/>}
      <div className="main-area">
        <header className="topbar">
          <div>
            <span className="eyebrow">FINANCIAL WORKSPACE</span>
            <h1>{navigation.find((item) => item.id === view)?.label}</h1>
          </div>
          <div className="topbar-actions">
            {isAuthenticated && (
              <div className="connection-control" aria-live="polite">
                <span className={liveStatus === 'Connected' ? 'connection-dot on' : 'connection-dot'} />
                <span>{liveStatus === 'Connected' ? 'Live connection' : liveStatus}</span>
                {(liveStatus === 'Connection failed' || liveStatus === 'Offline') && user?.isPlayer && (
                  <button type="button" className="connection-retry" onClick={() => setLiveRetryKey((v) => v + 1)}>Retry</button>
                )}
              </div>
            )}
            {isAuthenticated && user?.isPlayer && signedInOwner && new URLSearchParams(window.location.search).get('arenaMonitor') !== '1' &&
              <ArenaSocialCenter key={signedInOwner} revision={arenaRevision} onOpenArena={()=>navigate('arena')} onChanged={()=>setArenaRevision(v=>v+1)}/>}
            {view !== 'simulation' && <button type="button" className="button button-secondary" onClick={refresh}>Refresh</button>}
            {isAuthenticated ? (
              <div className="user-menu">
                <button type="button" className="qd-profile-shortcut" aria-label="Open my profile" onClick={() => navigate('profile')}><ProfileAvatar user={user} url={portrait.url}/></button>
                <div className="user-details"><strong>{user?.displayName || user?.username || 'Player'}</strong><small>{user?.role ? roleLabel(user.role) : 'Signed in'} · {user?.status || 'ACTIVE'}</small></div>
                <button type="button" className="button button-secondary"
                  onClick={() => void logout()} disabled={signingOut}>
                  {signingOut ? 'Signing out...' : 'Sign out'}
                </button>
              </div>
            ) : sessionStatus === 'loading' ? (
              <span className="muted">Checking session...</span>
            ) : suspendedNotice ? (
              <div className="auth-actions">
                <button type="button" className="button button-secondary"
                  onClick={() => void logout()} disabled={signingOut}>
                  {signingOut ? 'Signing out...' : 'Sign out / Switch account'}
                </button>
              </div>
            ) : (
              <div className="auth-actions">
                <a className="button button-secondary" href="/auth/login">Sign in</a>
                <a className="button button-primary" href="/auth/register">Create account</a>
              </div>
            )}
          </div>
        </header>

        <main className="content" data-view={view}>

          {actionError && <div className="alert alert-error" role="alert">{actionError}</div>}
          {sessionStatus === 'error' && (
            <div className="alert alert-error" role="alert">Authentication API unavailable: {sessionError}</div>
          )}
          {sessionStatus === 'loading' && <div className="alert" role="status">Checking your session...</div>}
          {sessionStatus === 'anonymous' && suspendedNotice && (
            <div className="alert alert-error" role="alert">
              <strong>Account suspended.</strong> Your QuantDesk account has been suspended by an administrator.
              Contact an administrator for reactivation. To use a different account, select Sign out / Switch account.
              Keycloak may ask you to confirm sign-out before you can sign in again.
            </div>
          )}
          {sessionStatus === 'anonymous' && !suspendedNotice && (
            <div className="alert">You're browsing as a guest. Sign in to access your virtual accounts and portfolio.</div>
          )}

          {view === 'overview' && <MarketOverview key={signedInOwner ?? 'guest'} authenticated={isAuthenticated} owner={signedInOwner}/> }

          {view === 'education' && <EducationCenter key={signedInOwner ?? 'guest'} player={!!(isAuthenticated && user?.isPlayer && signedInOwner)}/>}
          {view === 'simulation' && (isAuthenticated && user?.isPlayer && user.quantDeskUserId ? <SimulationDesk key={user.quantDeskUserId}/> : <div className="alert">Simulation is available to signed-in Players only.</div>)}

          {view === 'intelligence' && (
            isAuthenticated && user?.isPlayer && signedInOwner
              ? <PortfolioIntelligence key={`${signedInOwner}:${personalAccountId ?? 'none'}`} accountId={personalAccountId ?? null}/>
              : <div className="alert">Sign in as a Player to access Portfolio Intelligence.</div>
          )}

          {view === 'portfolio' && (
            <>
              {accountPanel}
              {personalAccount && (
                <PortfolioInsights currency={personalAccount.currency} cash={personalAccount.cashBalance}
                  valuation={currentValuation} history={balanceHistory} trades={recentTrades}
                  loading={insightsStatus === 'loading'} error={insightsError} />
              )}
              <section className="modules-panel portfolio-positions" aria-label="Portfolio holdings">
                <div className="section-heading">
                  <div><span className="eyebrow">YOUR HOLDINGS</span><h2>Portfolio positions</h2></div>
                  <label className="qd-table-search">Search holdings <input type="search" value={positionSearch} onChange={e => setPositionSearch(e.target.value)} placeholder="Instrument"/></label>
                </div>
                <p className="muted">Explore the investments you own, their average purchase cost and how they have performed. Estimated values use recent trading activity, not live market quotes.</p>
                {!isAuthenticated && <p className="muted">Sign in to see your holdings.</p>}
                {isAuthenticated && user?.isPlayer && accountStatus === 'ready' && !personalAccount && <p className="muted">Create a personal trading account to activate your portfolio.</p>}
                {isAuthenticated && accountStatus === 'forbidden' && <p className="muted">Portfolio access is unavailable until the Player role is active in this session.</p>}
                {personalAccount && insightsStatus === 'loading' && <p role="status">Loading your positions...</p>}
                {personalAccount && insightsStatus === 'error' && <div className="alert alert-error" role="alert">Unable to load positions: {insightsError}</div>}
                {personalAccount && currentValuation && currentValuation.positions.length === 0 && (
                  <div className="portfolio-empty">
                    <strong>No stock positions yet</strong>
                    <p>Your holdings will appear here after your first completed stock trade.</p>
                  </div>
                )}
                {personalAccount && currentValuation && currentValuation.positions.length > 0 && !currentValuation.positions.some(p => p.instrumentId.toLowerCase().includes(positionSearch.trim().toLowerCase())) && <p role="status">No holdings match this search.</p>}
                {personalAccount && currentValuation && currentValuation.positions.length > 0 && (
                  <div className="portfolio-table-scroll">
                    <table className="portfolio-table">
                      <thead><tr><th scope="col">Instrument</th><th scope="col">Owned shares <FinancialHelp topic="stocks"/></th><th scope="col">Available <FinancialHelp topic="notional"/></th><th scope="col">Reserved <FinancialHelp topic="notional"/></th><th scope="col">Avg. acquisition <FinancialHelp topic="basis"/></th><th scope="col">Cost basis <FinancialHelp topic="basis"/></th><th scope="col">Last trade mark <FinancialHelp topic="marks"/></th><th scope="col">Unrealized P&L <FinancialHelp topic="unrealized"/></th><th scope="col">Realized P&L <FinancialHelp topic="realized"/></th></tr></thead>
                      <tbody>
                        {currentValuation.positions.filter(p => p.instrumentId.toLowerCase().includes(positionSearch.trim().toLowerCase())).map((position) => {
                          const marked = position
                          return <tr key={position.instrumentId}>
                            <td><strong className="instrument-symbol">{position.instrumentId}</strong>{position.quantity === 0 && <small className="closed-position">Closed position</small>}</td>
                            <td>{position.quantity.toLocaleString('en-US')}</td>
                            <td>{position.availableShares.toLocaleString('en-US')}</td>
                            <td>{position.reservedShares.toLocaleString('en-US')}</td>
                            <td>{formatMoney(position.averageAcquisitionCost, positionCurrency)}</td>
                            <td>{formatMoney(position.costBasis, positionCurrency)}</td>
                            <td>{marked?.markPrice == null ? '—' : formatMoney(marked.markPrice, positionCurrency)}</td>
                            <td className={marked && (marked.unrealizedPnl ?? 0) < 0 ? 'money-negative' : marked && (marked.unrealizedPnl ?? 0) > 0 ? 'money-positive' : ''}>{marked?.unrealizedPnl == null ? '—' : formatMoney(marked.unrealizedPnl, positionCurrency)}</td>
                            <td className={position.realizedPnl < 0 ? 'money-negative' : position.realizedPnl > 0 ? 'money-positive' : ''}>{formatMoney(position.realizedPnl, positionCurrency)}</td>
                          </tr>
                        })}
                      </tbody>
                    </table>
                  </div>
                )}
              </section>
              <section className="modules-panel portfolio-journal" aria-label="Cash transaction journal">
                <div className="section-heading"><div><span className="eyebrow">YOUR ACTIVITY</span><h2>Transaction history <FinancialHelp topic="journal"/></h2></div><span className="muted">Deposits and completed trades</span></div>
                {accountStatus === 'ready' && !personalAccount && <p className="muted">Your transaction journal becomes available once you have an account.</p>}
                {personalAccount && journalStatus === 'loading' && <p role="status">Loading cash entries...</p>}
                {personalAccount && journalStatus === 'error' && <div className="alert alert-error" role="alert">Unable to load journal: {journalError}</div>}
                {personalAccount && journalStatus === 'ready' && cashJournal.length === 0 && <p className="muted">No cash entries found.</p>}
                {personalAccount && journalStatus === 'ready' && cashJournal.length > 0 && (
                  <div className="portfolio-table-scroll">
                    <table className="portfolio-table">
                      <thead><tr><th scope="col">Date</th><th scope="col">Event</th><th scope="col">Amount</th></tr></thead>
                      <tbody>
                        {cashJournal.map((entry) => (
                          <tr key={entry.id}>
                            <td>{formatDate(entry.createdAtUtc)}</td>
                            <td className="journal-event">{entry.eventKey.startsWith('initial-funding:') ? 'Initial virtual funding' : entry.eventKey.startsWith('stock-fill:') ? (entry.amount < 0 ? 'Stock trade · buy settlement' : 'Stock trade · sell settlement') : entry.eventKey}</td>
                            <td className={entry.amount < 0 ? 'money-negative' : 'money-positive'}>{formatMoney(entry.amount, positionCurrency)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                )}
              </section>
            </>
          )}

          {view === 'profile' && (
            isAuthenticated && user?.quantDeskUserId ? <ProfileSettings key={user.quantDeskUserId} user={user} avatar={portrait.url} avatarError={portrait.error}
              onAvatarChanged={() => setAvatarRevision(v => v + 1)} onProfileChanged={refresh} history={competitionHistory}
              hasAccount={accountStatus === 'ready' ? !!personalAccount : null} onArena={() => navigate('arena')} onLogout={() => void logout()}
              signingOut={signingOut} navPrefs={navPrefs} setNavPref={setNavPref}/>
              : <section className="qd-open-section"><h2>Your profile</h2><p>Sign in to manage your identity and preferences.</p><a className="button button-primary" href="/auth/login">Sign in</a></section>
          )}

          {view === 'arena' && (
            isAuthenticated && user?.isPlayer && user.quantDeskUserId
              ? <ArenaLobby key={user.quantDeskUserId} owner={user.quantDeskUserId} liveRevision={arenaRevision} liveConnected={liveStatus === 'Connected'} onExit={() => navigate('overview')} />
              : <div className="alert">Arena is available to signed-in Players only.</div>
          )}

          {view === 'administration' && (
            user?.isAdmin && user.quantDeskUserId
              ? <IdentityAdministration currentUserId={user.quantDeskUserId} isSuperuser={user.isSuperuser} />
              : <div className="alert alert-error">You need Admin or Session Organizer permissions to access administration.</div>
          )}

          {view === 'market-data' && (isAuthenticated && user?.isPlayer ?
            <Suspense fallback={<div role="status">Loading Market Data...</div>}>
              <MarketDataPage key={user.quantDeskUserId ?? 'market-data'} ownerId={user.quantDeskUserId} />
            </Suspense> : <p role="status">Market Data is available to authenticated players.</p>)}
          {view === 'modules' && (
            <section className="modules-panel">
              <div className="section-heading">
                <div><span className="eyebrow">PLATFORM FEATURES</span><h2>Explore modules</h2></div>
                <label className="qd-table-search">Search modules <input type="search" value={moduleSearch} onChange={e => setModuleSearch(e.target.value)} placeholder="Name or code"/></label>
              </div>
              <p className="muted">Explore the tools and workspaces available across QuantDesk. Some features are still in development.</p>
              {modulesLoading && <p role="status">Loading modules...</p>}
              {modulesError && <div className="alert alert-error" role="alert">{modulesError}</div>}
              {!modulesLoading && !modulesError && modules.length === 0 && <p>No registered modules yet.</p>}
              {!modulesLoading && !modulesError && modules.length > 0 && !modules.some(module => `${module.code} ${module.name} ${module.owner}`.toLowerCase().includes(moduleSearch.trim().toLowerCase())) && <p role="status">No modules match this search.</p>}
              <div className="module-list">
                {modules.filter(module => `${module.code} ${module.name} ${module.owner}`.toLowerCase().includes(moduleSearch.trim().toLowerCase())).map((module) => (
                  <div className="module-row" key={module.code}>
                    <span className="module-code">{module.code}</span>
                    <strong>{module.name}</strong>
                    <span className="module-owner">{module.owner}</span>
                  </div>
                ))}
              </div>
            </section>
          )}
          {view === 'research' &&
            (sessionStatus === 'authenticated' || sessionStatus === 'anonymous') &&
            !(isAuthenticated && user?.isPlayer) && (
              <div className="alert">
                Research Studio is available to authenticated players.
              </div>
            )}
        </main>
      </div>
    </div>
  )
}

import { useEffect, useRef, useState } from 'react'
import type { FormEvent } from 'react'
import { marketRequest, query } from './marketApi'
import type { Listing } from './marketApi'
import { brandfetchLogoUrl } from './brandfetchLogo'
import './instrumentExplorer.css'

export interface ExplorerCapabilities {
  resolver: boolean
  logos: boolean
  sync: boolean
  canSync: boolean
  acquisitionVenues: string[]
  resolverMaxResults: number
}

export interface ExplorerListing
  extends Omit<Listing, 'listingId' | 'currency'> {
  listingId: string | null
  currency: string | null
  status: string
  source: string
  sourceAsOf: string | null
  displayName: string | null
  productCode: string | null
  underlyingIsin: string | null
  contractMultiplier: number | null
  acquisitionSupported: boolean
  catalogued: boolean
  coverageStatus: string
  logoIsin: string | null
}

interface Page {
  items: ExplorerListing[]
  offset: number
  limit: number
  hasMore: boolean
  truncated: boolean
  source: string
  enrichmentStatus: string | null
}

interface SyncState {
  enabled: boolean
  running: boolean
  lastStartedUtc: string | null
  lastFinishedUtc: string | null
  lastStatus: string | null
  lastReason: string | null
  productsImported: number
  productsDiscovered: number
  lastProduct: string | null
  rows: number
  nextDueUtc: string | null
  nextProductIndex: number
  eurexSourceDate?: string | null
  productsEverImported?: number
  productsCurrent?: number
  productsNeverImported?: number
  productsPending?: number
  productsRetrying?: number
  productsEligible?: number
  xetraSourceDate?: string | null
  xetraStatus?: string | null
  xetraReason?: string | null
}

type Search = {
  source: 'catalog' | 'resolver'
  mode: 'name' | 'ticker' | 'isin'
  text: string
  venue: string
  kind: string
  underlying?: string
}

const initial: Search = {
  source: 'catalog',
  mode: 'name',
  text: '',
  venue: '',
  kind: ''
}

const base = '/api/market/explorer'

export function explorerPath(
  search: Search,
  offset: number,
  enrich: boolean
) {
  const params: Record<string, string | number> = {
    q: search.text.trim()
  }

  if (search.venue) {
    params.venue = search.venue
  }

  if (search.source === 'resolver') {
    params.mode = search.mode

    return base + '/resolve?' + query(params)
  }

  if (search.kind) {
    params.kind = search.kind
  }

  if (search.underlying) {
    params.underlyingIsin = search.underlying
  }

  return base + '/catalog?' + query({
    ...params,
    offset,
    limit: 20,
    enrich: String(enrich)
  })
}

export function listingKey(x: ExplorerListing) {
  return JSON.stringify([
    x.venue,
    x.isin,
    x.listingId,
    x.symbol,
    x.currency
  ])
}

export function canAcquire(
  x: ExplorerListing,
  capability: ExplorerCapabilities
) {
  return (
    x.acquisitionSupported &&
    capability.acquisitionVenues.includes(x.venue)
  )
}

// ============================================================
// Sparcero logo provider
//
// Backend-proxied PNG images.
// Retained for installations with a licensed Sparcero Logo API.
// ============================================================

let activeLogos = 0

const waiting: Array<() => void> = []

async function loadLogo(
  isin: string,
  signal: AbortSignal
): Promise<Blob | null> {
  if (activeLogos >= 2) {
    await new Promise<void>(
      resolve => waiting.push(resolve)
    )
  }

  activeLogos++

  try {
    if (signal.aborted) {
      return null
    }

    const r = await fetch(
      base + '/logos/' + encodeURIComponent(isin),
      {
        credentials: 'include',
        signal
      }
    )

    if (
      !r.ok ||
      r.headers.get('Content-Type')?.split(';')[0]
        !== 'image/png'
    ) {
      return null
    }

    const blob = await r.blob()

    return blob.size <= 131072 ? blob : null
  } catch {
    return null
  } finally {
    activeLogos--
    waiting.shift()?.()
  }
}

function SparceroLogo({
  isin,
  label,
  enabled
}: {
  isin: string | null
  label: string
  enabled: boolean
}) {
  const [url, setUrl] = useState<string | null>(null)

  useEffect(() => {
    setUrl(null)

    if (!enabled || !isin) {
      return
    }

    const controller = new AbortController()

    let objectUrl: string | null = null

    void loadLogo(
      isin,
      controller.signal
    ).then(blob => {
      if (!blob || controller.signal.aborted) {
        return
      }

      objectUrl = URL.createObjectURL(blob)

      setUrl(objectUrl)
    })

    return () => {
      controller.abort()

      if (objectUrl) {
        URL.revokeObjectURL(objectUrl)
      }
    }
  }, [isin, enabled])

  return (
    <span className="ix-icon" aria-hidden="true">
      {url ? (
        <img
          src={url}
          alt=""
          onError={() => setUrl(null)}
        />
      ) : (
        label.trim().slice(0, 2).toUpperCase()
      )}
    </span>
  )
}

// ============================================================
// Brandfetch logo provider
//
// Direct browser image loading.
// Uses only the public Brandfetch Client ID.
// No server-side downloading or persistent logo storage.
// ============================================================

function BrandfetchLogo({
  url,
  label
}: {
  url: string
  label: string
}) {
  const [failed, setFailed] = useState(false)

  return (
    <span className="ix-icon" aria-hidden="true">
      {failed ? (
        label.trim().slice(0, 2).toUpperCase()
      ) : (
        <img
          src={url}
          alt=""
          loading="lazy"
          decoding="async"
          referrerPolicy="strict-origin-when-cross-origin"
          onError={() => setFailed(true)}
        />
      )}
    </span>
  )
}

// ============================================================
// Unified logo component
//
// 1. Brandfetch, when configured.
// 2. Sparrowcero, when authorized and enabled.
// 3. Instrument initials.
// ============================================================

function Logo({
  isin,
  label,
  enabled
}: {
  isin: string | null
  label: string
  enabled: boolean
}) {
  const brandfetchUrl = brandfetchLogoUrl(
    isin,
    import.meta.env.VITE_BRANDFETCH_CLIENT_ID
  )

  if (brandfetchUrl) {
    return (
      <BrandfetchLogo
        key={brandfetchUrl}
        url={brandfetchUrl}
        label={label}
      />
    )
  }

  return (
    <SparceroLogo
      isin={isin}
      label={label}
      enabled={enabled}
    />
  )
}

// ============================================================
// Instrument Explorer
// ============================================================

export default function InstrumentExplorer({
  capabilities,
  onSelect
}: {
  capabilities: ExplorerCapabilities
  onSelect: (
    row: ExplorerListing,
    tab: 'Coverage' | 'Datasets'
  ) => void
}) {
  const [form, setForm] = useState<Search>(initial)

  const [committed, setCommitted] =
    useState<Search>(initial)

  const [page, setPage] = useState<Page | null>(null)

  const [chosen, setChosen] =
    useState<ExplorerListing | null>(null)

  const [busy, setBusy] = useState(false)

  const [error, setError] = useState('')

  const [sync, setSync] =
    useState<SyncState | null>(null)

  const [syncMessage, setSyncMessage] = useState('')
  const [syncOpen, setSyncOpen] = useState(false)

  const current = useRef<AbortController | null>(null)

  async function search(
    next: Search,
    offset = 0
  ) {
    current.current?.abort()

    const controller = new AbortController()

    current.current = controller

    setBusy(true)
    setError('')
    setChosen(null)
    setPage(null)
    setCommitted(next)

    try {
      const result = await marketRequest<Page>(
        explorerPath(
          next,
          offset,
          capabilities.resolver
        ),
        'GET',
        undefined,
        controller.signal
      )

      if (!controller.signal.aborted) {
        setPage(result)
      }
    } catch (e) {
      if (!controller.signal.aborted) {
        setError(
          e instanceof Error
            ? e.message
            : 'Instrument search failed'
        )
      }
    } finally {
      if (!controller.signal.aborted) {
        setBusy(false)
      }
    }
  }

  useEffect(() => {
    void search(initial)

    return () => current.current?.abort()
  }, [])

  async function syncStatus() {
    try {
      setSync(
        await marketRequest<SyncState>(
          base + '/sync'
        )
      )

      setSyncMessage('')
    } catch (e) {
      setSyncMessage(
        e instanceof Error
          ? e.message
          : 'Unable to read synchronization status'
      )
    }
  }

  // Only poll while the synchronization panel is expanded.
  // Schedule the next request after the previous one completes.
  useEffect(() => {
    if (!syncOpen || !capabilities.sync) {
      return
    }

    const controller = new AbortController()
    let timer: ReturnType<typeof setTimeout> | undefined

    async function poll() {
      try {
        const result = await marketRequest<SyncState>(
          base + '/sync',
          'GET',
          undefined,
          controller.signal
        )

        if (!controller.signal.aborted) {
          setSync(result)
          setSyncMessage('')
        }
      } catch (e) {
        if (!controller.signal.aborted) {
          setSyncMessage(
            e instanceof Error
              ? e.message
              : 'Unable to read synchronization status'
          )
        }
      } finally {
        if (!controller.signal.aborted) {
          timer = setTimeout(() => void poll(), 5000)
        }
      }
    }

    void poll()

    return () => {
      controller.abort()
      if (timer !== undefined) {
        clearTimeout(timer)
      }
    }
  }, [syncOpen, capabilities.sync])

  function submit(e: FormEvent) {
    e.preventDefault()

    void search({
      ...form,
      underlying: undefined
    })
  }

  function options(row: ExplorerListing) {
    const next: Search = {
      ...initial,
      venue: 'XEUR',
      kind: 'Option',
      underlying: row.underlyingIsin ?? row.isin
    }

    setForm(next)

    void search(next)
  }

  const results = page?.items ?? []

  return (
    <section
      className="ix-explorer"
      aria-label="Instrument Explorer"
    >
      <div className="ix-header">
        <div>
          <h3>Instrument Explorer</h3>

          <p>
            Find a listing by name, ticker or ISIN.
            Historical availability is checked separately.
          </p>
        </div>

        <span className="ix-label">
          European markets
        </span>
      </div>

      <form
        onSubmit={submit}
        className="ix-search"
      >
        <label>
          Universe

          <select
            value={form.source}
            onChange={e =>
              setForm({
                ...form,
                source: e.target.value as Search['source'],
                venue: '',
                kind: '',
                underlying: undefined
              })
            }
          >
            <option value="catalog">
              Exchange catalog
            </option>

            {capabilities.resolver && (
              <option value="resolver">
                Sparcero discovery
              </option>
            )}
          </select>
        </label>

        {form.source === 'resolver' && (
          <label>
            Search by

            <select
              value={form.mode}
              onChange={e =>
                setForm({
                  ...form,
                  mode: e.target.value as Search['mode']
                })
              }
            >
              <option value="name">
                Company name
              </option>

              <option value="ticker">
                Ticker
              </option>

              <option value="isin">
                ISIN
              </option>
            </select>
          </label>
        )}

        <label className="ix-query">
          Instrument

          <input
            value={form.text}
            maxLength={128}
            placeholder="Company, ticker or ISIN"
            onChange={e =>
              setForm({
                ...form,
                text: e.target.value
              })
            }
          />
        </label>

        {form.source === 'catalog' ? (
          <label>
            Venue

            <select
              value={form.venue}
              onChange={e =>
                setForm({
                  ...form,
                  venue: e.target.value
                })
              }
            >
              <option value="">
                All venues
              </option>

              <option>XETR</option>
              <option>XEUR</option>
            </select>
          </label>
        ) : (
          <label>
            Operating MIC (optional)

            <input
              value={form.venue}
              maxLength={4}
              placeholder="XPAR"
              onChange={e =>
                setForm({
                  ...form,
                  venue: e.target.value.toUpperCase()
                })
              }
            />
          </label>
        )}

        {form.source === 'catalog' && (
          <label>
            Asset type

            <select
              value={form.kind}
              onChange={e =>
                setForm({
                  ...form,
                  kind: e.target.value
                })
              }
            >
              <option value="">
                All assets
              </option>

              {[
                'Equity',
                'ETF',
                'ETN',
                'ETC',
                'Option',
                'Future',
                'Bond',
                'Fund',
                'Warrant',
                'Other',
                'Unknown'
              ].map(x => (
                <option key={x}>
                  {x}
                </option>
              ))}
            </select>
          </label>
        )}

        <button
          className="md-primary"
          disabled={
            busy ||
            (
              form.source === 'resolver' &&
              !form.text.trim()
            )
          }
        >
          Search
        </button>
      </form>

      {committed.underlying && (
        <p className="ix-info">
          Option chain · underlying {committed.underlying}

          {' '}

          <button
            onClick={() => {
              setForm(initial)
              void search(initial)
            }}
          >
            Clear chain
          </button>
        </p>
      )}

      {busy && (
        <p role="status">
          Searching instruments…
        </p>
      )}

      {error && (
        <p role="alert" className="md-error">
          {error}
        </p>
      )}

      {page?.truncated && (
        <p className="ix-info">
          Resolver returned a bounded result.
          Refine your name, MIC or ticker
          for specific listings.
        </p>
      )}

      {page?.enrichmentStatus === 'Unavailable' && (
        <p className="ix-info">
          Company name enrichment unavailable;
          showing official exchange descriptions.
        </p>
      )}

      {page && !results.length && (
        <p>
          No matching listings.
          Try another search or switch universe.
        </p>
      )}

      {results.length > 0 && (
        <div className="ix-results">
          <div className="ix-list">

            {results.map(row => (
              <button
                type="button"
                className={
                  'ix-row' +
                  (
                    chosen &&
                    listingKey(chosen) === listingKey(row)
                      ? ' ix-selected'
                      : ''
                  )
                }
                key={listingKey(row)}
                onClick={() => setChosen(row)}
              >
                <Logo
                  key={row.logoIsin ?? row.isin}
                  isin={row.logoIsin}
                  label={row.symbol ?? row.name}
                  enabled={capabilities.logos}
                />

                <span className="ix-name">
                  <strong>
                    {row.displayName ?? row.name}
                  </strong>

                  <small>
                    {row.symbol ?? '—'} · {row.venue}
                    {' · '}
                    {row.kind}
                  </small>

                  <small>
                    {row.isin}

                    {row.expiry
                      ? ' · ' +
                        row.expiry +
                        ' · ' +
                        (row.strike ?? '—') +
                        ' ' +
                        (row.optionRight ?? '')
                      : ''}
                  </small>
                </span>

                <span className="ix-status">
                  <span>
                    {row.currency ?? '—'}
                  </span>

                  <small>
                    {canAcquire(row, capabilities)
                      ? 'Coverage not checked'
                      : 'Discovery only'}
                  </small>
                </span>
              </button>
            ))}

            {page?.source === 'catalog' && (
              <div className="md-actions ix-pagination">
                <button
                  disabled={!page.offset || busy}
                  onClick={() =>
                    void search(
                      committed,
                      Math.max(
                        0,
                        page.offset - page.limit
                      )
                    )
                  }
                >
                  Previous
                </button>

                <span>
                  {page.offset + 1}–
                  {page.offset + results.length}
                </span>

                <button
                  disabled={!page.hasMore || busy}
                  onClick={() =>
                    void search(
                      committed,
                      page.offset + page.limit
                    )
                  }
                >
                  Next
                </button>
              </div>
            )}
          </div>

          <aside className="ix-detail">
            {chosen ? (
              <>
                <div className="ix-detail-heading">
                  <Logo
                    isin={chosen.logoIsin}
                    label={chosen.symbol ?? chosen.name}
                    enabled={capabilities.logos}
                  />

                  <div>
                    <h4>
                      {chosen.displayName ?? chosen.name}
                    </h4>

                    <p>
                      {chosen.symbol ?? '—'}
                      {' · '}
                      {chosen.venue}
                    </p>
                  </div>
                </div>

                <dl>
                  <dt>Exchange description</dt>
                  <dd>{chosen.name}</dd>

                  <dt>ISIN</dt>
                  <dd>{chosen.isin}</dd>

                  <dt>Venue / currency</dt>
                  <dd>
                    {chosen.venue}
                    {' / '}
                    {chosen.currency ?? 'Unknown'}
                  </dd>

                  <dt>Listing</dt>
                  <dd>
                    {chosen.listingId ??
                      'Resolver candidate (no official listing ID)'}
                  </dd>

                  <dt>Source</dt>
                  <dd>
                    {chosen.source}
                    {chosen.sourceAsOf
                      ? ' · ' + chosen.sourceAsOf
                      : ''}
                  </dd>

                  <dt>Listing status</dt>
                  <dd>{chosen.status}</dd>

                  {chosen.expiry && (
                    <>
                      <dt>Expiration</dt>
                      <dd>{chosen.expiry}</dd>

                      <dt>Strike / right</dt>
                      <dd>
                        {chosen.strike ?? '—'}
                        {' / '}
                        {chosen.optionRight ?? '—'}
                      </dd>

                      <dt>Multiplier</dt>
                      <dd>
                        {chosen.contractMultiplier ?? '—'}
                      </dd>
                    </>
                  )}
                </dl>

                {canAcquire(chosen, capabilities) ? (
                  <>
                    <button
                      className="md-primary"
                      onClick={() =>
                        onSelect(chosen, 'Coverage')
                      }
                    >
                      Check date coverage
                    </button>

                    <button
                      onClick={() =>
                        onSelect(chosen, 'Datasets')
                      }
                    >
                      Prepare verified dataset
                    </button>
                  </>
                ) : (
                  <p>
                    This venue is discovery-only.
                    Downloading is not enabled by
                    the current market-data policy.
                  </p>
                )}

                {(
                  chosen.kind === 'Equity' ||
                  chosen.underlyingIsin
                ) && (
                  <button
                    onClick={() => options(chosen)}
                  >
                    Browse Eurex option chain
                  </button>
                )}
              </>
            ) : (
              <p>
                Select a listing to view its details
                and historical-data actions.
              </p>
            )}
          </aside>
        </div>
      )}

      {capabilities.sync && (
        <details
          className="ix-sync"
          onToggle={e => setSyncOpen(e.currentTarget.open)}
        >
          <summary>
            Reference synchronization
          </summary>

          <div className="md-actions">
            <button
              type="button"
              onClick={() => void syncStatus()}
            >
              Refresh status
            </button>

            {capabilities.canSync && (
              <button
                onClick={async () => {
                  try {
                    await marketRequest(
                      base + '/sync',
                      'POST'
                    )

                    setSyncMessage('Sync queued')

                    await syncStatus()
                  } catch (e) {
                    setSyncMessage(
                      e instanceof Error
                        ? e.message
                        : 'Sync failed'
                    )
                  }
                }}
              >
                Queue sync
              </button>
            )}
          </div>

          {syncMessage && (
            <p role="status">
              {syncMessage}
            </p>
          )}

          {sync && (
            <div className="ix-sync-progress">
              <p>
                {sync.running
                  ? 'Running'
                  : sync.lastStatus ?? 'Not run'}
                {' · '}
                {sync.productsImported} products this cycle
                {' · '}
                {sync.rows} applied rows
                {sync.lastProduct
                  ? ' · ' + sync.lastProduct
                  : ''}
                {sync.lastReason
                  ? ' · ' + sync.lastReason
                  : ''}
              </p>

              {sync.eurexSourceDate && (
                <>
                  <p>Eurex · source {sync.eurexSourceDate}</p>

                  <progress
                    aria-label="Eurex initial catalog completion"
                    max={Math.max(1, sync.productsDiscovered)}
                    value={sync.productsEverImported ?? 0}
                  />

                  <p>
                    {sync.productsEverImported ?? 0}/
                    {sync.productsDiscovered} imported at least once
                    {' · '}
                    {sync.productsNeverImported ?? 0} not yet imported
                  </p>

                  <progress
                    aria-label="Eurex current snapshot completion"
                    max={Math.max(1, sync.productsDiscovered)}
                    value={sync.productsCurrent ?? 0}
                  />

                  <p>
                    {sync.productsCurrent ?? 0}/
                    {sync.productsDiscovered} current
                    {' · '}
                    {sync.productsPending ?? 0} pending
                    {' (including '}
                    {sync.productsRetrying ?? 0} waiting to retry)
                  </p>
                </>
              )}

              {sync.xetraStatus && (
                <p>
                  Xetra · {sync.xetraStatus}
                  {sync.xetraSourceDate
                    ? ' · source ' + sync.xetraSourceDate
                    : ''}
                  {sync.xetraReason
                    ? ' · ' + sync.xetraReason
                    : ''}
                </p>
              )}

              {sync.nextDueUtc && (
                <p>
                  Next cycle: {new Date(sync.nextDueUtc).toLocaleString()}
                </p>
              )}
            </div>
          )}
        </details>
      )}

      {capabilities.resolver && (
        <small>
          Reference enrichment by Sparcero.
          Delayed market data by Sparcero and
          Deutsche Börse where enabled.
        </small>
      )}
    </section>
  )
}

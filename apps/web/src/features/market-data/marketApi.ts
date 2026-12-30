export interface Listing {
  venue: string; isin: string; listingId: string; name: string; symbol: string | null
  kind: string; currency: string; expiry: string | null; strike: number | null; optionRight: string | null
}
export interface Day {
  date: string; state?: string; status?: string; calendarStatus?: string; recommendedAction?: string
  provider: string | null; tradeCount: number | null; coverage: string | null
}
export interface Dataset {
  datasetId: string; datasetVersion: string; createdAtUtc: string
  manifest: {
    venue: string; isin: string; from: string; to: string; completeness: string; tradeCount: number
    csvSha256: string; eventsSha256: string; csvBytes: number; eventsBytes: number
    days: Array<{date: string; state: string; provider: string | null; coverage: string | null; tradeCount: number}>
  }
}
export interface Trade {
  provider: string; tradeId: string; executionVenue: string; isin: string
  currency: string; price: number; quantity: number; eventTimeUtc: string
}
export interface EventRow {sequence: number; trade: Trade; elapsedTicks: number}
export interface Replay {offset: number; nextOffset: number; hasMore: boolean; totalTrades: number; events: EventRow[]}
export interface Bar {startUtc: string; currency: string; open: number; high: number; low: number; close: number; volume: number; tradeCount: number}
export interface Schedule {id: string; venue: string; isin: string; includeToday: boolean; nextDueUtc: string; lastStatus: string | null; lastReason: string | null}
export interface ScheduleList {items: Schedule[]; canSchedule: boolean}
export interface Project {id: string; name: string}
export interface Inventory {venue: string; isin: string; indexedDays: number; snapshotDays: number; partialDays: number; indexedTradeCount: number}
export interface Diagnostics {metrics: {completed: number; rejected: number; ingestionRuns: number; ingestionFailures: number; nativeDatasetMounts: boolean}; ingestionEnabled: boolean; maxDays: number; maxRows: number}
export const datasetBase = '/api/market/datasets'
export const datasetPath = (d: Dataset) => `${datasetBase}/${encodeURIComponent(d.datasetId)}/${encodeURIComponent(d.datasetVersion)}`
export function query(params: Record<string, string | number>) {
  return new URLSearchParams(Object.entries(params).map(([key,value])=>[key,String(value)])).toString()
}
export async function marketRequest<T>(path: string, method = 'GET', body?: unknown, signal?: AbortSignal): Promise<T> {
  const headers: Record<string,string> = {Accept:'application/json'}
  if (method !== 'GET') {
    const token = await fetch('/api/auth/csrf', {credentials:'include',cache:'no-store',signal})
    if (!token.ok) throw new Error('Authentication required')
    const data = await token.json() as {csrfToken?:string}
    if (!data.csrfToken) throw new Error('Missing CSRF token')
    headers['X-CSRF-TOKEN'] = data.csrfToken
  }
  if (body !== undefined) headers['Content-Type']='application/json'
  const response = await fetch(path, {method,headers,credentials:'include',cache:'no-store',signal,
    body:body===undefined?undefined:JSON.stringify(body)})
  if (!response.ok) {
    const error = await response.json().catch(()=>({})) as {code?:string}
    throw new Error(error.code ?? `HTTP ${response.status}`)
  }
  if (response.status===204) return undefined as T
  return response.json() as Promise<T>
}
export async function acquireOne(venue:string,isin:string,date:string):Promise<{status:string;provider:string|null;coverage:string|null;sha256:string|null}> {
  const token=await fetch('/api/auth/csrf',{credentials:'include',cache:'no-store'})
  if(!token.ok) throw new Error('Authentication required')
  const {csrfToken}=await token.json() as {csrfToken?:string}
  if(!csrfToken) throw new Error('Missing CSRF token')
  const r=await fetch('/api/market/trades/acquire?'+query({venue,isin,date}),{
    method:'POST',credentials:'include',headers:{'X-CSRF-TOKEN':csrfToken},cache:'no-store'})
  if(!r.ok) {
    const error=await r.json().catch(()=>({})) as {code?:string}
    throw new Error(error.code??`HTTP ${r.status}`)
  }
  // Fully consume/verify the server's response before reporting completion.
  const bytes=await r.arrayBuffer()
  const sha256=r.headers.get('X-QD-Market-Sha256')
  const actual=Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),b=>b.toString(16).padStart(2,'0')).join('')
  if(!sha256||sha256!==actual) throw new Error('Archive SHA-256 mismatch')
  return {status:r.headers.get('X-QD-Market-Status')??'unknown',provider:r.headers.get('X-QD-Market-Provider'),coverage:r.headers.get('X-QD-Market-Coverage'),sha256}
}

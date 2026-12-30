import type { OptionHolding } from '../../portfolio/components/OptionHoldings'
import { ArenaHttpError, isUuid } from './lobbyApi'
export type ArenaPortfolio = { accountId: string; currency: string; cashBalance: number; availableCash: number; reservedCash: number; realizedPnl: number; nav: number | null; optionPositions?: OptionHolding[]; optionMarketValue?: number | null; positions: { instrumentId: string; quantity: number; availableShares: number; reservedShares: number; costBasis?: number; averageAcquisitionCost?: number; realizedPnl?: number }[] }
export type DepthLevel = { price: number; quantity: number }
export type ArenaMarket = { instrumentId: string; step: number; referencePrice: number; plannedAtUtc: string; history?: { step: number; price: number; atUtc: string }[] | null; book?: { sequence: number; bids: DepthLevel[]; asks: DepthLevel[] } | null }
export type ArenaOrder = { orderId: string; instrumentId: string; side: string; quantity: number; limitPrice: number; filledQuantity: number; remainingQuantity: number; reservationStatus: string; submissionState: string; submissionReconciled: boolean; cancellationCommandId?: string | null; cancellationState?: string | null; cancellationReconciled?: boolean }
export async function readTradingView(matchId: string, accountId: string, signal: AbortSignal, fetcher: typeof fetch = fetch) {
  if (!isUuid(matchId) || !isUuid(accountId)) throw new Error('Trading account is not assigned.')
  const root = `/api/arena/matches/${encodeURIComponent(matchId)}`
  async function get<T>(name: string, allowMissing = false): Promise<T | null> {
    const response = await fetcher(`${root}/${name}`, { credentials: 'same-origin', cache: 'no-store', redirect: 'error', signal, headers: { Accept: 'application/json' } })
    if (allowMissing && (response.status === 404 || response.status === 204)) return null
    if (!response.ok) throw new ArenaHttpError(response.status)
    if (!response.headers.get('content-type')?.includes('application/json')) throw new Error('Invalid trading response.')
    return await response.json() as T
  }
  const [portfolio, market, orders] = await Promise.all([get<ArenaPortfolio>('portfolio'), get<ArenaMarket>('market', true), get<ArenaOrder[]>('orders')])
  if (!portfolio || portfolio.accountId !== accountId || portfolio.currency !== 'USD' || !Array.isArray(portfolio.positions) ||
      ![portfolio.cashBalance, portfolio.availableCash, portfolio.reservedCash, portfolio.realizedPnl].every(Number.isFinite) || !Array.isArray(orders)) throw new Error('Invalid or mismatched trading account response.')
  if (market && (!Number.isFinite(market.referencePrice) || market.referencePrice <= 0 || !Number.isFinite(Date.parse(market.plannedAtUtc)))) throw new Error('Invalid market reference.')
  if (market?.book && (!Number.isSafeInteger(market.book.sequence) || ![market.book.bids,market.book.asks].every(levels => Array.isArray(levels) && levels.length <= 10 && levels.every(l=>Number.isFinite(l.price)&&l.price>0&&Number.isSafeInteger(l.quantity)&&l.quantity>0)))) throw new Error('Invalid market depth.')
  if (market?.history && (!Array.isArray(market.history) || !market.history.every((p,i,a)=>Number.isSafeInteger(p.step)&&p.step>=0&&Number.isFinite(p.price)&&p.price>0&&Number.isFinite(Date.parse(p.atUtc))&&(i===0||p.step>a[i-1].step)))) throw new Error('Invalid market history.')
  return { portfolio, market, orders }
}

export type TradingCommand = { kind: 'submit'; orderId: string; side: 'Buy' | 'Sell'; quantity: number; limitPrice: number } | { kind: 'cancel'; orderId: string; commandId: string }
export type TradingDecision = { orderId: string; commandId: string; decision: 'Accepted' | 'Rejected'; reconciled: boolean }
export function commandKey(matchId: string, accountId: string) { return `quantdesk.arena.command.v1:${matchId}:${accountId}` }
export function validCommand(c: TradingCommand): boolean {
  return !!c && isUuid(c.orderId) && (c.kind === 'cancel' ? isUuid(c.commandId) && c.orderId !== c.commandId :
    c.kind === 'submit' && ['Buy', 'Sell'].includes(c.side) && Number.isSafeInteger(c.quantity) && c.quantity >= 1 && c.quantity <= 100000 &&
    Number.isFinite(c.limitPrice) && c.limitPrice > 0 && c.limitPrice <= 1000000 && Number(c.limitPrice.toFixed(4)) === c.limitPrice)
}
export function orderProblem(c: TradingCommand, portfolio: ArenaPortfolio, instrument: string): string | null {
  if (!validCommand(c)) return 'Enter a valid quantity and a limit price with up to four decimal places.'
  if (c.kind === 'cancel') return null
  if (c.side === 'Buy' && c.quantity*c.limitPrice > portfolio.availableCash + 0.0000001) return 'Insufficient available cash.'
  if (c.side === 'Sell' && c.quantity > (portfolio.positions.find(p=>p.instrumentId===instrument)?.availableShares ?? 0)) return 'Insufficient available shares. Short selling is disabled.'
  return null
}
export function confirmedCommand(command: TradingCommand, orders: ArenaOrder[]): string | null {
  const order=orders.find(o=>o.orderId===command.orderId)
  if (!order) return null
  if (command.kind==='submit') {
    if(order.side!==command.side || order.quantity!==command.quantity || order.limitPrice!==command.limitPrice || !order.submissionReconciled) return null
    return ['Accepted','Rejected'].includes(order.submissionState) ? order.submissionState : null
  }
  return order.cancellationCommandId===command.commandId && order.cancellationReconciled && ['Accepted','Rejected'].includes(order.cancellationState ?? '') ? order.cancellationState! : null
}
export function loadCommand(storage: Pick<Storage, 'getItem'>, key: string): TradingCommand | null {
  const raw = storage.getItem(key)
  if (!raw) return null
  const command = JSON.parse(raw) as TradingCommand
  if (!validCommand(command)) throw new Error('Saved trading command is invalid. Contact the operator.')
  return command
}
export async function sendCommand(matchId: string, c: TradingCommand, signal: AbortSignal, fetcher: typeof fetch = fetch): Promise<TradingDecision> {
  if (!isUuid(matchId) || !validCommand(c)) throw new Error('Invalid order command.')
  const token = await fetcher('/api/auth/csrf', { credentials: 'same-origin', cache: 'no-store', signal, redirect: 'error' })
  if (!token.ok) throw new ArenaHttpError(token.status)
  const { csrfToken } = await token.json() as { csrfToken?: string }
  if (!csrfToken) throw new Error('Missing CSRF token.')
  const root = `/api/arena/matches/${encodeURIComponent(matchId)}/orders`
  const response = await fetcher(c.kind === 'submit' ? root : `${root}/${encodeURIComponent(c.orderId)}/cancel`, {
    method: 'POST', credentials: 'same-origin', cache: 'no-store', redirect: 'error', signal,
    headers: { 'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrfToken },
    body: JSON.stringify(c.kind === 'submit' ? { orderId: c.orderId, side: c.side, quantity: c.quantity, limitPrice: c.limitPrice } : { commandId: c.commandId })
  })
  if (!response.ok) {
    let detail: string | undefined, code: string | undefined
    try { const body = await response.json() as {error?: unknown;code?:unknown}; if (typeof body.error === 'string' && body.error.length < 240) detail = body.error; if(typeof body.code==='string' && body.code.length<80) code=body.code } catch { /* no JSON error body */ }
    throw new ArenaHttpError(response.status, detail, code)
  }
  const d = await response.json() as TradingDecision
  if (d.orderId !== c.orderId || d.commandId !== (c.kind === 'submit' ? c.orderId : c.commandId) || !['Accepted', 'Rejected'].includes(d.decision) || typeof d.reconciled !== 'boolean')
    throw new Error('Unverified exchange response. Retry the same command.')
  return d
}
export type ArenaResult = { forfeiture?: import('../types/lobby').ArenaForfeiture | null; matchId: string; outcome: 'Win' | 'Loss' | 'Draw'; finalMark: number; score: { startingCash?: number; realizedPnl?: number; unrealizedPnl?: number; marketValue?: number; finalEquity: number; totalPnl: number; returnFraction: number }; opponent: { finalEquity: number; returnFraction: number }; metrics: { maximumDrawdown: number; periodVolatility: number | null; periodSharpe: number | null }; equity: { atUtc: string; equity: number; markPrice?: number; cash?: number; shares?: number }[] }
export async function readResult(matchId: string, signal: AbortSignal, fetcher: typeof fetch = fetch): Promise<ArenaResult> {
  const response = await fetcher(`/api/arena/matches/${encodeURIComponent(matchId)}/result`, { credentials: 'same-origin', cache: 'no-store', redirect: 'error', signal })
  if (!response.ok) throw new ArenaHttpError(response.status)
  const result = await response.json() as ArenaResult
  if (result.matchId !== matchId || !['Win','Loss','Draw'].includes(result.outcome) || !Number.isFinite(result.score?.finalEquity) || !Array.isArray(result.equity)) throw new Error('Invalid final result.')
  if(result.forfeiture && (!['Surrender','Abandonment'].includes(result.forfeiture.reason) || typeof result.forfeiture.youForfeited!=='boolean' || !Number.isFinite(Date.parse(result.forfeiture.decidedAtUtc)) || result.outcome!==(result.forfeiture.youForfeited?'Loss':'Win'))) throw new Error('Invalid forfeiture result.')
  return result
}

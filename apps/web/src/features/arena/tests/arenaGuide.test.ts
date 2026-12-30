import { expect, test } from 'vitest'
import { guideSeen, rememberGuide, secondsRemaining } from '../api/arenaGuide'
import { readTradingView } from '../api/tradingView'
const store = () => { const map = new Map<string,string>(); return { getItem: (key: string) => map.get(key) ?? null, setItem: (key: string, value: string) => { map.set(key,value) } } }
test('tutorial acknowledgement is per account and rules version', () => {
  const storage = store(); expect(guideSeen(storage,'a','v1')).toBe(false)
  rememberGuide(storage,'a','v1'); expect(guideSeen(storage,'a','v1')).toBe(true)
  expect(guideSeen(storage,'b','v1')).toBe(false); expect(guideSeen(storage,'a','v2')).toBe(false)
})
test('storage failure does not prevent tutorial entry', () => {
  const broken = { getItem: () => { throw new Error('denied') }, setItem: () => { throw new Error('denied') } }
  rememberGuide(broken,'a','v1'); expect(guideSeen(broken,'a','v1')).toBe(false)
})
test('countdown uses server sample and clamps at zero', () => {
  const start = '2026-01-01T00:00:00Z', end = '2026-01-01T00:00:05Z'
  expect(secondsRemaining(end,start,1100)).toBe(4)
  expect(secondsRemaining(end,start,6000)).toBe(0)
  expect(secondsRemaining(end,undefined,0)).toBeNull()
})
const matchId = '10000000-0000-4000-8000-000000000001', accountId = '20000000-0000-4000-8000-000000000002'
const portfolio = { accountId, currency: 'USD', cashBalance: 10000, availableCash: 10000, reservedCash: 0, realizedPnl: 0, nav: null, positions: [] }
function fixture(owner = accountId) { const calls: string[] = []; const fetcher: typeof fetch = async (url, init) => {
  calls.push(String(url)); expect(init?.credentials).toBe('same-origin'); const path = String(url)
  return new Response(JSON.stringify(path.endsWith('/portfolio') ? { ...portfolio, accountId: owner } : path.endsWith('/orders') ? [] : {}), { status: path.endsWith('/market') ? 404 : 200, headers: { 'content-type': 'application/json' } })
}; return { fetcher, calls } }
test('read-only trading view tolerates missing first quote without inventing prices', async () => {
  const { fetcher, calls } = fixture(); const result = await readTradingView(matchId,accountId,new AbortController().signal,fetcher)
  expect(result.market).toBeNull(); expect(result.portfolio).toEqual(portfolio); expect(calls.length).toBe(3)
})
test('trading view rejects mismatched account', async () => {
  await expect(readTradingView(matchId,accountId,new AbortController().signal,fixture(matchId).fetcher)).rejects.toThrow('mismatched trading account')
})

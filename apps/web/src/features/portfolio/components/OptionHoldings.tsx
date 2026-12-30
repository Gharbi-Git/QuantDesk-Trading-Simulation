import {FinancialHelp} from '../../education/FinancialHelp'
export type OptionHolding = {
  instrumentId: string
  underlyingId: string
  kind: 'Call' | 'Put'
  strike: number
  multiplier: number
  expiresAtMarketUtc: string
  quantity: number
  reservedContracts: number
  availableContracts: number
  costBasis: number
  averagePremium: number | null
  realizedPnl: number
  expired: boolean
  markPremium: number | null
  markAsOfUtc: string | null
  markSource: string | null
  marketValue: number | null
  unrealizedPnl: number | null
}

function money(value: number, currency: string) {
  return new Intl.NumberFormat('en-US', {style:'currency', currency, minimumFractionDigits:2, maximumFractionDigits:2}).format(value)
}
function displayDate(value: string) {
  const d = new Date(value)
  return Number.isNaN(d.getTime()) ? '—' : d.toLocaleString()
}

export function OptionHoldings({ rows, marketValue, currency, competition = false }: { rows?: OptionHolding[]; marketValue?: number | null; currency: string; competition?: boolean }) {
  const amount = (n: number | null | undefined) => n == null || !Number.isFinite(n) ? 'Unavailable' : money(n, currency)
  const premium = (n: number | null) => n == null || !Number.isFinite(n) ? 'Unavailable' : new Intl.NumberFormat('en-US', {style:'currency', currency, minimumFractionDigits:2, maximumFractionDigits:4}).format(n)
  return <section className="insights-detail-card" aria-label="Options holdings">
    <div className="insights-card-title"><div><span className="eyebrow">DERIVATIVES</span><h3>Options holdings <FinancialHelp topic="options"/></h3></div><span className="muted">Value: {amount(marketValue)}</span></div>
    {rows === undefined ? <p className="muted">Options information is not available.</p> : rows.length === 0 ? <div className="insights-chart-empty trade-empty"><strong>No options positions yet</strong><p>Confirmed option holdings will appear here when options trading is available. {competition ? 'These holdings belong only to this competition.' : 'Competition holdings are separate from this account.'}</p></div> :
      <div className="insights-trade-scroll"><table className="portfolio-table insights-trade-table">
        <thead><tr><th>Contract <FinancialHelp topic="premium"/></th><th>Contracts <FinancialHelp topic="optionReservations"/></th><th>Avg. premium <FinancialHelp topic="basis"/></th><th>Mark <FinancialHelp topic="optionMark"/></th><th>Value <FinancialHelp topic="optionMark"/></th><th>Unrealized P&amp;L <FinancialHelp topic="unrealized"/></th><th>Realized P&amp;L <FinancialHelp topic="realized"/></th></tr></thead>
        <tbody>{rows.map(row => <tr key={row.instrumentId}>
          <td><strong>{row.underlyingId} {row.kind} {premium(row.strike)}</strong><small>{row.instrumentId} · {row.multiplier} units / contract</small><small>{row.expired ? 'Expired' : row.quantity === 0 ? 'Closed' : 'Open'} · Market expiry {row.expiresAtMarketUtc}</small></td>
          <td>{row.quantity}<small>{row.availableContracts} available · {row.reservedContracts} reserved</small></td>
          <td>{premium(row.averagePremium)}<small>Basis {amount(row.costBasis)}</small></td>
          <td>{premium(row.markPremium)}{row.markAsOfUtc && <small>{displayDate(row.markAsOfUtc)}</small>}{row.markSource && <small>{row.markSource}</small>}</td>
          <td>{amount(row.marketValue)}</td><td className={(row.unrealizedPnl ?? 0) < 0 ? 'money-negative' : (row.unrealizedPnl ?? 0) > 0 ? 'money-positive' : ''}>{amount(row.unrealizedPnl)}</td>
          <td className={row.realizedPnl < 0 ? 'money-negative' : row.realizedPnl > 0 ? 'money-positive' : ''}>{amount(row.realizedPnl)}</td>
        </tr>)}</tbody>
      </table></div>}
    <details className="valuation-details"><summary>About options accounting</summary><p>A call has a positive expiration payoff when the underlying is above the strike; a put when it is below. Premiums are per underlying unit. Contract value equals premium × multiplier × contracts. Unrealized gain or loss compares the current mark with the acquisition cost. Missing prices are not replaced with purchase prices.</p><a href="./#education/call" target="_blank" rel="noopener noreferrer">Long call lesson ↗</a> · <a href="./#education/put" target="_blank" rel="noopener noreferrer">Long put lesson ↗</a> · <a href="./#education/expiration" target="_blank" rel="noopener noreferrer">Expiration lesson ↗</a></details>
  </section>
}

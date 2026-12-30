import { expect, test } from 'vitest'
import { renderToStaticMarkup } from 'react-dom/server'
import { OptionHoldings } from '../components/OptionHoldings'
import type { OptionHolding } from '../components/OptionHoldings'

const holding: OptionHolding = {instrumentId:'fixture-call',underlyingId:'fixture-stock',kind:'Call',strike:100,multiplier:100,
  expiresAtMarketUtc:'2030-02-01T00:00:00Z',quantity:2,reservedContracts:0,availableContracts:2,costBasis:600,averagePremium:3,
  realizedPnl:0,expired:false,markPremium:null,markAsOfUtc:null,markSource:null,marketValue:null,unrealizedPnl:null}
test('empty options data does not create sample holdings',()=>{
  const markup=renderToStaticMarkup(<OptionHoldings rows={[]} marketValue={0} currency="USD" />)
  expect(markup).toContain('No options positions yet');expect(markup).not.toContain('fixture-call')
})
test('missing provider information is not represented as empty or zero',()=>{
  const markup=renderToStaticMarkup(<OptionHoldings currency="USD" />)
  expect(markup).toContain('Options information is not available');expect(markup).toContain('Value: Unavailable')
})
test('option position displays actual missing marks and source only when supplied',()=>{
  const markup=renderToStaticMarkup(<OptionHoldings rows={[holding]} marketValue={null} currency="USD" competition />)
  expect(markup).toContain('fixture-call');expect(markup).toContain('Unavailable');expect(markup).not.toContain('$900.00')
  const priced=renderToStaticMarkup(<OptionHoldings rows={[{...holding,markPremium:4.5,markAsOfUtc:'2026-12-03T12:00:00Z',markSource:'fixture-only',marketValue:900,unrealizedPnl:300}]} marketValue={900} currency="USD" competition />)
  expect(priced).toContain('$900.00');expect(priced).toContain('$300.00');expect(priced).toContain('fixture-only')
})

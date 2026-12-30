/* Read-only integration smoke check. Paste in the logged-in QuantDesk DevTools console.
   Assumes the M01 pilot SAP equity and SAP Eurex catalog imports are retained. */
(async () => {
  const base = '/api/market/explorer';
  const assert = (ok, msg) => { if (!ok) throw new Error(msg); };
  const get = async (p) => {
    const r = await fetch(p, { credentials: 'include', cache: 'no-store' });
    if (!r.ok) throw new Error(p + ': ' + r.status + ' ' + await r.text());
    return r.json();
  };
  const caps = await get(base + '/capabilities');
  assert(caps.acquisitionVenues.sort().join(',') === 'XETR,XEUR', 'Acquisition venue policy changed');
  const equities = await get(base + '/catalog?q=DE0007164600&venue=XETR&kind=Equity&limit=20&enrich=' + caps.resolver);
  const sap = equities.items.find(x => x.isin === 'DE0007164600' && x.venue === 'XETR');
  assert(sap && sap.symbol === 'SAP' && sap.listingId && sap.catalogued, 'SAP identity not preserved');
  assert(sap.coverageStatus === 'NotChecked', 'Discovery claimed data availability');
  const chain = await get(base + '/catalog?venue=XEUR&kind=Option&underlyingIsin=DE0007164600&limit=20');
  assert(chain.items.length > 0, 'Retained SAP chain not found');
  assert(chain.items.every(x => x.venue === 'XEUR' && x.kind === 'Option' && x.underlyingIsin === sap.isin &&
    x.listingId && x.expiry && x.strike != null && ['Call','Put'].includes(x.optionRight) && x.logoIsin === sap.isin), 'Invalid option identity');
  const next = await get(base + '/catalog?venue=XEUR&kind=Option&underlyingIsin=DE0007164600&limit=20&offset=20');
  if (chain.hasMore) {
    const ids = new Set(chain.items.map(x => x.listingId));
    assert(next.items.length > 0 && next.items.every(x => !ids.has(x.listingId)), 'Duplicate pagination');
  }
  const coverage = await get('/api/market/catalog/coverage?venue=XETR&isin=DE0007164600&from=2026-12-15&to=2026-12-15');
  assert(coverage.days.length === 1 && coverage.days[0].date === '2026-12-15', 'Coverage scope mismatch');
  if (caps.resolver) {
    const resolved = await get(base + '/resolve?mode=isin&q=DE0007164600');
    assert(resolved.items.every(x => x.isin === sap.isin &&
      x.acquisitionSupported === caps.acquisitionVenues.includes(x.venue)), 'Resolver scope violation');
    console.log('Resolver candidates:', resolved.items.length, 'truncated:', resolved.truncated);
  }
  if (caps.logos) {
    const logo = await fetch(base + '/logos/' + sap.isin, {credentials:'include'});
    assert(logo.ok || logo.status === 404, 'Unexpected logo failure: ' + logo.status);
    if (logo.ok) {
      assert(logo.headers.get('Content-Type')?.startsWith('image/png'), 'Unexpected image type');
      const bytes = new Uint8Array(await logo.arrayBuffer());
      assert(bytes.length <= 131072 && bytes.slice(0,8).join(',') === '137,80,78,71,13,10,26,10', 'Invalid PNG');
    } else console.log('No provider logo; initials fallback expected');
  }
  const invalid = await fetch(base + '/catalog?limit=101');
  assert(invalid.status === 400, 'Unbounded page accepted');
  if (caps.sync) console.log('Reference sync status:', await get(base + '/sync'));
  console.table([sap, ...chain.items.slice(0,3)]);
  console.log('M01_P10_EXPLORER_ACCEPTANCE_OK', {sapIsin:sap.isin, optionPage:chain.items.length, coverage:coverage.days[0].state, resolver:caps.resolver, logos:caps.logos});
})().catch(console.error);

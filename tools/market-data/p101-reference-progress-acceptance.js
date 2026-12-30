/* Read-only, logged-in QuantDesk browser console check. Run after first sync cycle has
   discovered products. Repeat after backend restart and the initial cycle. */
(async () => {
    const check = (ok, message) => { if (!ok) throw new Error(message); };
    const get = async path => {
        const r = await fetch('/api/market/explorer' + path, {
            credentials: 'include', cache: 'no-store'
        });
        if (!r.ok) throw new Error(path + ': ' + r.status);
        return r.json();
    };
    const caps = await get('/capabilities');
    check(caps.sync, 'Synchronization is disabled');
    const deadline = Date.now() + 180000;
    let sync;
    do {
        sync = await get('/sync');
        if (sync.eurexSourceDate && sync.productsDiscovered > 0) break;
        await new Promise(resolve => setTimeout(resolve, 5000));
    } while (Date.now() < deadline);
    check(sync.eurexSourceDate, 'No durable discovery yet; inspect status and retry');
    const numeric = ['productsDiscovered', 'productsEverImported', 'productsCurrent',
        'productsNeverImported', 'productsPending', 'productsRetrying', 'productsEligible'];
    for (const key of numeric) {
        check(Number.isInteger(sync[key]) && sync[key] >= 0, 'Invalid counter: ' + key);
    }
    check(sync.productsDiscovered > 0, 'Empty discovered universe');
    check(sync.productsCurrent <= sync.productsEverImported, 'Current exceeds imported');
    check(sync.productsEverImported + sync.productsNeverImported === sync.productsDiscovered, 'Initial coverage mismatch');
    check(sync.productsCurrent + sync.productsPending === sync.productsDiscovered, 'Current coverage mismatch');
    check(sync.productsRetrying + sync.productsEligible === sync.productsPending, 'Queue counter mismatch');
    check(sync.nextProductIndex === sync.productsCurrent, 'Compatibility counter mismatch');
    const sap = await get('/catalog?q=DE0007164600&venue=XETR&kind=Equity&limit=20');
    check(sap.items.some(x => x.isin === 'DE0007164600' && x.symbol === 'SAP'), 'Existing Xetra catalogue unavailable');
    console.log('P10.1 synchronization snapshot', JSON.stringify(sync, null, 2));
    console.log('M01_P101_REFERENCE_PROGRESS_OK', {
        sourceDate: sync.eurexSourceDate, discovered: sync.productsDiscovered,
        imported: sync.productsEverImported, current: sync.productsCurrent,
        pending: sync.productsPending, retrying: sync.productsRetrying,
        xetraSourceDate: sync.xetraSourceDate
    });
})().catch(console.error);

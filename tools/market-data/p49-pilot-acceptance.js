/*
Paste into an authenticated QuantDesk browser console after applying 003 and enabling MarketDatasets.
One archived XEUR option day from P1-P3 acceptance. This does not acquire new provider data,
create schedules, launch native execution or make trades. It saves an idempotent owner dataset.
*/
(async () => {
  const request = {venue:'XEUR',isin:'DE000F4EV1X9',from:'2026-12-28',to:'2026-12-28',allowPartial:false,allowMissing:false}
  const base='/api/market/datasets'
  const check=(ok,msg)=>{if(!ok)throw new Error(msg)}
  const get=async url=>{const r=await fetch(url,{credentials:'include',cache:'no-store'});check(r.ok,await r.clone().text());return r.json()}
  const token=await get('/api/auth/csrf')
  const create=async()=>{const r=await fetch(base,{method:'POST',credentials:'include',headers:{'Content-Type':'application/json','X-CSRF-TOKEN':token.csrfToken},body:JSON.stringify(request)});check(r.ok,await r.clone().text());return r.json()}
  const d=await create(), repeated=await create()
  check(d.datasetVersion===repeated.datasetVersion,'Dataset version not deterministic')
  check(d.manifest.tradeCount===5,'Expected the five validated pilot trades')
  check(d.manifest.days[0].excludedSourcePretradeRecordCount===7,'Missing pretrade provenance')
  const path=base+'/'+encodeURIComponent(d.datasetId)+'/'+d.datasetVersion
  const sha=async bytes=>Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256',bytes)),x=>x.toString(16).padStart(2,'0')).join('')
  const csv=await fetch(path+'/csv',{credentials:'include'});check(csv.ok,'CSV download failed')
  check(await sha(await csv.arrayBuffer())===d.manifest.csvSha256,'CSV hash mismatch')
  let offset=0, total=0, events=[]
  do{
    const page=await get(path+'/replay?offset='+offset+'&limit=2')
    check(page.nextOffset>=offset && (!page.hasMore || page.nextOffset>offset),'Replay cursor invalid')
    for(const e of page.events){check(e.sequence===total,'Replay sequence mismatch');total++;events.push(e)}
    offset=page.nextOffset
    if(!page.hasMore)break
  }while(total<=d.manifest.tradeCount)
  check(total===d.manifest.tradeCount,'Replay coverage mismatch')
  const bars=await get(path+'/bars?seconds=3600&limit=1000')
  check(bars.reduce((n,b)=>n+b.tradeCount,0)===total,'Bar count mismatch')
  const bundle=await fetch(path+'/bundle',{credentials:'include'});check(bundle.ok,'Bundle download failed')
  const bundleBytes=await bundle.arrayBuffer()
  const hash=await sha(bundleBytes)
  check(hash===bundle.headers.get('X-QD-Dataset-Sha256'),'Bundle hash mismatch')
  const url=URL.createObjectURL(new Blob([bundleBytes],{type:'application/zip'}))
  const a=document.createElement('a');a.href=url;a.download='QuantDesk-P49-Eurex-Pilot.zip';a.click();setTimeout(()=>URL.revokeObjectURL(url),2000)
  console.log('M01_P49_PILOT_DATASET_OK',{datasetId:d.datasetId,datasetVersion:d.datasetVersion,csvSha256:d.manifest.csvSha256,bundleSha256:hash,tradeCount:total,bars:bars.length})
  console.table(events.map(e=>({sequence:e.sequence,...e.trade})))
})().catch(console.error);

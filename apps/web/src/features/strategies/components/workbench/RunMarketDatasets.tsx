import {useEffect,useRef,useState} from 'react'
import {marketRequest} from '../../../market-data/marketApi'
import {attachmentPath} from '../../../market-data/marketSdk'
import type {Attachment,MarketPlan,MarketCapabilities} from '../../../market-data/marketSdk'
import type {MarketRunDataset} from '../../api/researchExecutionContracts'
import './run-market-datasets.css'

export function RunMarketDatasets({projectId,selected,plan,onApply,busy,onCancel}:{
  projectId:string;selected:MarketRunDataset[];plan:MarketPlan|null;
  onApply:(datasets:MarketRunDataset[],plan:MarketPlan|null)=>void;busy:boolean;onCancel:()=>void
}){
  const [open,setOpen]=useState(false)
  const [caps,setCaps]=useState<MarketCapabilities|null>(null)
  const [items,setItems]=useState<Attachment[]>([])
  const [draft,setDraft]=useState<MarketRunDataset[]>([])
  const [pending,setPending]=useState<MarketPlan|null>(null)
  const [error,setError]=useState('')
  const [loading,setLoading]=useState(false)
  const dialog=useRef<HTMLDialogElement>(null)
  useEffect(()=>{
    const element=dialog.current;if(!open||!element)return
    element.showModal();return()=>{if(element.open)element.close()}
  },[open])
  useEffect(()=>{
    if(!open)return
    const controller=new AbortController()
    setLoading(true);setError('');setCaps(null);setItems([])
    void (async()=>{
      try{
        const c=await marketRequest<MarketCapabilities>('/api/market/sdk/capabilities?projectId='+encodeURIComponent(projectId),'GET',undefined,controller.signal)
        if(controller.signal.aborted)return
        setCaps(c)
        if(c.nativeBinding){
          const response=await marketRequest<{items:Attachment[]}>(attachmentPath(projectId),'GET',undefined,controller.signal)
          if(!controller.signal.aborted)setItems(response.items.filter(x=>x.format==='csv'&&/^md-(xetr|xeur)-[a-z0-9]{12}$/.test(x.datasetId)&&/^[a-f0-9]{64}$/.test(x.datasetVersion)))
        }
      }catch(e){if(!controller.signal.aborted)setError(e instanceof Error?e.message:'Dataset discovery failed')}
      finally{if(!controller.signal.aborted)setLoading(false)}
    })()
    return()=>controller.abort()
  },[open,projectId])
  function toggle(x:Attachment){
    if(draft.some(d=>d.alias===x.alias))setDraft(draft.filter(d=>d.alias!==x.alias))
    else if(draft.length+(pending?1:0)<4)setDraft([...draft,{datasetId:x.datasetId,version:x.datasetVersion,alias:x.alias,format:'csv'}])
  }
  function addPlan(){
    const yesterday=new Date(Date.now()-86400000).toISOString().slice(0,10)
    setPending({venue:'XETR',isin:'',from:yesterday,to:yesterday,alias:'market_trades'})
  }
  const planValid=!pending||(/^[A-Z0-9]{12}$/.test(pending.isin)&&/^[a-z][a-z0-9_]{0,63}$/.test(pending.alias)&&pending.from&&pending.to&&pending.from<=pending.to&&!draft.some(x=>x.alias===pending.alias))
  const draftValid=draft.every(d=>items.some(i=>i.alias===d.alias&&i.datasetId===d.datasetId&&i.datasetVersion===d.version))
  return <>
    <button type="button" className="rs-tool-button" disabled={busy} onClick={()=>{setDraft([...selected]);setPending(plan?{...plan}:null);setOpen(true)}} title="Choose market data for the next run">
      Datasets ({selected.length+(plan?1:0)})
    </button>
    {busy&&<button type="button" className="rs-tool-button" onClick={onCancel}>Cancel data preparation</button>}
    {open&&<dialog ref={dialog} className="rs-market-run-dialog" onCancel={()=>setOpen(false)}>
      <h2>Market data for next run</h2>
      <p>Choose immutable project attachments, or declare a range to acquire automatically before Run. No provider access inside Python.</p>
      {error&&<p role="alert">{error}</p>}
      {loading?<p role="status">Loading market permissions…</p>:caps?.nativeBinding?<>
        <div className="rs-market-options">
          {items.map(x=><label key={x.id}><input type="checkbox" checked={draft.some(d=>d.alias===x.alias&&d.datasetId===x.datasetId&&d.version===x.datasetVersion)}
            disabled={!draft.some(d=>d.alias===x.alias)&&draft.length+(pending?1:0)>=4} onChange={()=>toggle(x)}/>
            <span><strong>{x.alias}</strong><small>{x.datasetId} · {x.datasetVersion.slice(0,12)}</small></span></label>)}
          {!items.length&&<p>No market dataset attachments yet.</p>}
        </div>
        {caps.automaticAcquisition&&(!pending?<button type="button" disabled={draft.length>=4} onClick={addPlan}>Declare data range</button>:<fieldset>
          <legend>Automatically prepare on Run</legend>
          <label>Venue<select value={pending.venue} onChange={e=>setPending({...pending,venue:e.target.value})}><option>XETR</option><option>XEUR</option></select></label>
          <label>ISIN<input value={pending.isin} maxLength={12} onChange={e=>setPending({...pending,isin:e.target.value.toUpperCase()})}/></label>
          <label>From<input type="date" value={pending.from} onChange={e=>setPending({...pending,from:e.target.value})}/></label>
          <label>To<input type="date" value={pending.to} onChange={e=>setPending({...pending,to:e.target.value})}/></label>
          <label>Alias<input value={pending.alias} maxLength={64} onChange={e=>setPending({...pending,alias:e.target.value})}/></label>
          <button onClick={()=>setPending(null)}>Remove declared range</button>
        </fieldset>)}
        <p>Up to {caps.maxNativeCount} CSV datasets, {Math.floor(caps.maxNativeBytes/1048576)} MiB total. Selected files are mounted read-only under <code>/datasets</code>.</p>
        <pre>import quantdesk as qd{'\n'}trades = qd.market.trades(alias="{pending?.alias||draft[0]?.alias||'market_trades'}")</pre>
      </>:<p>Native market dataset binding is not enabled for this project.</p>}
      <footer><button onClick={()=>setOpen(false)}>Cancel</button><button onClick={()=>{onApply([],null);setOpen(false)}}>Clear selection</button>
        <button disabled={loading||!caps?.nativeBinding||!planValid||!draftValid||draft.length+(pending?1:0)>4||(!!pending&&!caps.automaticAcquisition)} onClick={()=>{onApply(draft,pending);setOpen(false)}}>Use for next run</button></footer>
    </dialog>}
  </>
}

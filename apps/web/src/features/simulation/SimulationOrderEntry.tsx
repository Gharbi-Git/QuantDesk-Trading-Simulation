import { useEffect,useState } from 'react'
import { money,ticketError,validTicket,type Command,type Session } from './simulationApi'
export type Side='Buy'|'Sell'
export type QuotePick={side:Side;price:number;sequence:number}
export function SimulationOrderEntry({session,locked,nativeReady,pick,onOrder}:{session:Session;locked:boolean;nativeReady:boolean;pick:QuotePick|null;onOrder:(fields:Partial<Command>)=>void}){
  const [buy,setBuy]=useState({quantity:'10',price:(session.asks[0]?.price??session.reference).toFixed(2),policy:'Limit' as 'Limit'|'ProtectedMarket'})
  const [sell,setSell]=useState({quantity:'10',price:(session.bids[0]?.price??session.reference).toFixed(2),policy:'Limit' as 'Limit'|'ProtectedMarket'})
  useEffect(()=>{if(pick)(pick.side==='Buy'?setBuy:setSell)(old=>({...old,price:pick.price.toFixed(2)}))},[pick])
  const running=session.state==='Running',a=session.account
  return <section className="sd-panel sd-ticket-panel sd-dual-ticket"><div className="sd-section-head"><h3>Order entry</h3><a href="./#education/orders" target="_blank" rel="noopener noreferrer" title="Financial lessons">Help ↗</a></div>
    {(['Buy','Sell'] as const).map(side=>{
      const draft=side==='Buy'?buy:sell,update=side==='Buy'?setBuy:setSell,depth=side==='Buy'?session.asks:session.bids,quote=depth[0]?.price
      const error=ticketError(side,draft.quantity,draft.price,a,draft.policy,depth),enabled=running&&nativeReady&&!locked&&!error
      return <div key={side} className={`sd-order-side sd-order-${side.toLowerCase()}`}><div className="sd-section-head"><strong>{side.toUpperCase()}</strong><button type="button" disabled={locked||quote===undefined} onClick={()=>{if(quote!==undefined)update(d=>({...d,price:quote.toFixed(2)}))}} title="Copy current opposite quote; does not submit">{side==='Buy'?'Ask':'Bid'} {quote===undefined?'—':money(quote)}</button></div>
      <div className="sd-order-fields"><label>Ticker<select aria-label={`${side} ticker`} value={session.instrument} disabled><option>{session.instrument}</option></select></label><label>Order type<select aria-label={`${side} order type`} value={draft.policy} disabled={locked} onChange={e=>update(d=>({...d,policy:e.target.value as typeof d.policy}))}><option value="Limit">Limit (GTC)</option><option value="ProtectedMarket">Market (IOC)*</option></select></label><label>Quantity<input aria-label={`${side} quantity`} value={draft.quantity} type="number" step="1" min="1" max="1000" aria-invalid={running&&!!error} disabled={locked} onChange={e=>update(d=>({...d,quantity:e.target.value}))}/></label><label>{draft.policy==='Limit'?'Limit price':side==='Buy'?'Maximum price':'Minimum price'}<input aria-label={`${side} price`} value={draft.price} type="number" step="0.01" min="0.01" max="10000" disabled={locked} onChange={e=>update(d=>({...d,price:e.target.value}))}/></label></div>
      <small>{side==='Buy'?`Reserve ${validTicket(draft.quantity,draft.price)?money(Number(draft.quantity)*Number(draft.price)):'—'} · Available ${money(a.availableCash)}`:`Available shares: ${a.availableShares}`}</small>
      {running&&error&&<p className="sd-ticket-error" role="status">{error}</p>}
      <button type="button" className={`sd-submit sd-submit-${side.toLowerCase()}`} disabled={!enabled} onClick={()=>{if(enabled)onOrder({side,quantity:Number(draft.quantity),price:Number(draft.price),policy:draft.policy})}}>Submit {side.toLowerCase()}</button></div>})}
    {!running&&<small>{session.state==='Waiting'?'Start the session to trade.':session.state==='Paused'?'Resume the session to trade.':'Session completed.'}</small>}
    <small>* Market IOC uses explicit price protection. Limit remainder rests. No short selling.</small>
  </section>
}

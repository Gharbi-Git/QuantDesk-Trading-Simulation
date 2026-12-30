import {FinancialHelp} from '../../education/FinancialHelp'
import { OptionHoldings } from '../../portfolio/components/OptionHoldings'
import { useEffect, useRef, useState } from 'react'
import type { CSSProperties } from 'react'
import type { ArenaMatch } from '../types/lobby'
import { secondsRemaining } from '../api/arenaGuide'
import { commandKey, loadCommand, readResult, readTradingView, validCommand, orderProblem, confirmedCommand } from '../api/tradingView'
import type { ArenaResult, TradingCommand } from '../api/tradingView'
import { ArenaHttpError, lobbyError } from '../api/lobbyApi'
import { readActivity, loadLayout, defaultLayout } from '../api/workstation'
import type { Activity, Layout } from '../api/workstation'
import { ArenaProChart } from './ArenaProChart'
import { ArenaQuantIntelligence } from './ArenaQuantIntelligence'
import { ArenaDepthSummary, ArenaRiskReward } from './ArenaProfessionalTools'
import {forfeitResultTitle} from '../api/rejoin'
import {ArenaOrderActions} from './ArenaOrderActions'
import {cancelBatch, replacementDraft} from '../api/orderManagement'
import type {ArenaOrder,TradingDecision} from '../api/tradingView'
import { indicativePosition } from '../api/professional'
import { ArenaPostAnalysis } from './ArenaPostAnalysis'
import { contactNotice } from '../api/contact'
import { sendWithBusyRetry, isMarketBusy, accountOrderPreview, prepareExitDraft, orderStatus, formatReturn } from '../api/reliability'

function Clock({ deadline, serverNow }: { deadline: string | null; serverNow?: string }) {
  const [elapsed, setElapsed] = useState(0)
  useEffect(() => {
    const anchor = performance.now(); setElapsed(0)
    const id = window.setInterval(() => setElapsed(performance.now() - anchor), 200)
    return () => window.clearInterval(id)
  }, [deadline, serverNow])
  const seconds = secondsRemaining(deadline, serverNow, elapsed)
  return <div className="arena-clock" role="timer" aria-label="Estimated server time remaining">{seconds === null ? '—' : `${Math.floor(seconds / 60)}:${String(seconds % 60).padStart(2, '0')}`}{seconds!==null&&seconds<=30&&<small className="arena-clock-warning">{seconds===0?'Awaiting server state':'Closing soon'}</small>}</div>
}
const quote = (n: number) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD', minimumFractionDigits: 2, maximumFractionDigits: 4 }).format(n)
const cash = (n: number) => new Intl.NumberFormat('en-US', { style: 'currency', currency: 'USD' }).format(n)
export function ArenaMatchStage({ match, tradingEnabled, owner, onExit, onSurrender, lobbyStale=false }: { match: ArenaMatch; tradingEnabled: boolean; owner:string; onExit:()=>void; onSurrender?:()=>void; lobbyStale?:boolean }) {
  const readOnly=new URLSearchParams(window.location.search).get('arenaMonitor')==='1'
  const layoutKey=`quantdesk.arena.workspace.v1:${owner}:${readOnly?'monitor':'main'}`
  const [layout,setLayout]=useState<Layout>(()=>loadLayout(localStorage,layoutKey))
  const [activity,setActivity]=useState<Activity|null>(null)
  const [activityError,setActivityError]=useState(false)
  const [orderFilter,setOrderFilter]=useState<'all'|'working'|'terminal'>('all')
  const [ledger,setLedger]=useState<'positions'|'orders'|'tape'>('orders')
  const [layoutOpen,setLayoutOpen]=useState(false)
  const [exitOpen,setExitOpen]=useState(false)
  function updateLayout(v:Layout){setLayout(v);try{localStorage.setItem(layoutKey,JSON.stringify(v))}catch{/* preferences optional */}}
  const [view, setView] = useState<(Awaited<ReturnType<typeof readTradingView>> & { receivedAt: number }) | null>(null)
  const [error, setError] = useState('')
  const [side, setSide] = useState<'Buy' | 'Sell'>('Buy')
  const [quantity, setQuantity] = useState('1')
  const [price, setPrice] = useState('')
  const [pending, setPending] = useState<TradingCommand | null>(null)
  const [message, setMessage] = useState('')
  const [busy, setBusy] = useState(false)
  const [points, setPoints] = useState<{ step: number; price: number; atUtc: string }[]>([])
  const inFlight = useRef(false)
  const mutation = useRef<AbortController|null>(null)
  useEffect(()=>()=>mutation.current?.abort(),[match.matchId])
  const account = match.yourAccountId
  const key = account ? commandKey(match.matchId, account) : ''
  useEffect(() => {
    if (!key) return
    const recover = () => { try { setPending(loadCommand(localStorage, key)) } catch (e) { setMessage(lobbyError(e)) } }
    recover(); window.addEventListener('storage', recover)
    return () => window.removeEventListener('storage', recover)
  }, [key])
  async function execute(command?: TradingCommand, batchIds?: string[]) {
    if (readOnly || !key || !active || inFlight.current || !navigator.locks || (batchIds && !account)) return
    inFlight.current = true; setBusy(true); setMessage('')
    const controller=new AbortController();mutation.current=controller
    let batchPrefix=''
    try {
      await navigator.locks.request(key, {signal:controller.signal}, async () => {
        const saved = loadCommand(localStorage, key)
        if (batchIds && saved) throw new Error('Resolve your previous command before bulk cancellation.')
        async function transmit(actual:TradingCommand, recovering:boolean):Promise<TradingDecision> {
          controller.signal.throwIfAborted()
          if(!validCommand(actual))throw new Error('Invalid trading command.')
          localStorage.setItem(key, JSON.stringify(actual)); setPending(actual)
          try {
            const decision = await sendWithBusyRetry(match.matchId, actual, AbortSignal.any([controller.signal,AbortSignal.timeout(20000)]))
            if (decision.reconciled) { localStorage.removeItem(key); setPending(null) }
            return decision
          } catch (e) {
            // Only an explicit first-attempt pre-admission result may clear an intent.
            // Never infer that a retry with an uncertain earlier outcome did not execute.
            if (!recovering && isMarketBusy(e)) {
              localStorage.removeItem(key); setPending(null)
            } else if (!recovering && e instanceof ArenaHttpError && (e.status === 400 || e.status === 409)) {
              try {
                const latest = await readTradingView(match.matchId, account!, AbortSignal.any([controller.signal,AbortSignal.timeout(8000)]))
                if (actual.kind === 'submit' && !latest.orders.some(o => o.orderId === actual.orderId) ||
                    actual.kind === 'cancel' && latest.orders.some(o => o.orderId === actual.orderId && !o.cancellationCommandId)) {
                  localStorage.removeItem(key); setPending(null)
                }
              } catch { /* retain command if verification is unavailable */ }
            }
            throw e
          }
        }
        if(batchIds){
          batchPrefix=`Cancellation batch: 0 cancelled, 0 already terminal, ${batchIds.length} selected. `
          const result=await cancelBatch(batchIds,async()=>{
            const latest=await readTradingView(match.matchId,account!,AbortSignal.any([controller.signal,AbortSignal.timeout(8000)]))
            return latest.orders
          },async (c,recovering)=>transmit(c,recovering),controller.signal,()=>crypto.randomUUID(),p=>{
            batchPrefix=`Cancellation batch: ${p.cancelled} cancelled, ${p.alreadyTerminal} already terminal, ${p.total} selected. `
            setMessage(batchPrefix+'Processing…')
          })
          setMessage(`Cancellation batch: ${result.cancelled} cancelled, ${result.alreadyTerminal} already terminal, ${result.total} selected. ${result.stopped?result.reason:'Finished. Check current orders and reservations.'}`)
        }else{
          const actual = saved ?? command
          if (!actual || !validCommand(actual)) throw new Error('Enter a valid limit price and quantity.')
          if (saved && command && JSON.stringify(saved) !== JSON.stringify(command)) throw new Error('Resolve your previous command first.')
          const decision=await transmit(actual,!!saved)
          setMessage(`${decision.decision} by exchange. ${decision.reconciled ? 'Financial state reconciled.' : 'Settlement pending; check orders.'}`)
        }
      })
    } catch (e) { setMessage(batchPrefix+lobbyError(e) + ' Check orders; retry the saved command if shown.') }
    finally { mutation.current=null; inFlight.current = false; setBusy(false) }
  }
  function copyReplacement(order:ArenaOrder){
    if(readOnly||!active||busy||pending||error)return
    const draft=replacementDraft(order);if(!draft)return
    setSide(draft.side);setQuantity(draft.quantity);setPrice(draft.price)
    setMessage('Cancelled remainder copied to ticket. Review the new limit and quantity. No new order submitted.')
    document.querySelector('.arena-order-entry')?.scrollIntoView({block:'nearest'})
    document.querySelector<HTMLInputElement>('.arena-order-fields input')?.focus({preventScroll:true})
  }
  const active = match.state === 'Running' && !match.forfeiture && tradingEnabled && !!account
  useEffect(() => {
    setView(null); setError(''); setPoints([])
    if (!active || !account) return
    const controller = new AbortController(); let timer: ReturnType<typeof setTimeout> | undefined
    async function refresh() {
      try {
        const next = await readTradingView(match.matchId, account!, AbortSignal.any([controller.signal, AbortSignal.timeout(8000)]))
        if (!controller.signal.aborted) { setView({...next,receivedAt:Date.now()}); setError(''); const market = next.market
          if (market?.history?.length) setPoints(market.history.map(p=>({step:p.step,price:p.price,atUtc:p.atUtc})))
          else if (market) setPoints(old => old.some(p => p.step === market.step) ? old : [...old, { step: market.step, price: market.referencePrice, atUtc:market.plannedAtUtc }].slice(-192))
          // Same cross-tab lock as submission: clear only a verified, reconciled saved command.
          if (!readOnly && navigator.locks && key) void navigator.locks.request(key,{ifAvailable:true},lock=>{
            if(!lock || controller.signal.aborted) return
            const saved=loadCommand(localStorage,key); if(!saved)return
            const decision=confirmedCommand(saved,next.orders)
            if(decision){localStorage.removeItem(key);setPending(null);setMessage(`${decision} · financial state reconciled.`)}
          }).catch(()=>{ /* retain on storage failure */ })
        }
      } catch (e) { if (!controller.signal.aborted) setError(lobbyError(e)) }
      if (!controller.signal.aborted) timer = setTimeout(refresh, 2000)
    }
    void refresh()
    return () => { controller.abort(); clearTimeout(timer) }
  }, [active, account, match.matchId, key,readOnly])
  useEffect(()=>{setActivity(null);setActivityError(false);if(!active)return;const c=new AbortController();let timer:ReturnType<typeof setTimeout>|undefined;async function refresh(){try{const a=await readActivity(match.matchId,AbortSignal.any([c.signal,AbortSignal.timeout(10000)]));if(!c.signal.aborted){setActivity(a);setActivityError(false)}}catch{if(!c.signal.aborted)setActivityError(true)}if(!c.signal.aborted)timer=setTimeout(refresh,4000)}void refresh();return()=>{c.abort();clearTimeout(timer)}},[active,match.matchId])
  useEffect(()=>{function keydown(e:KeyboardEvent){if(document.querySelector(".arena-info-dialog[open]"))return;if(readOnly||!active||e.ctrlKey||e.metaKey||e.altKey||e.repeat||e.target instanceof HTMLElement&&e.target.closest('input,textarea,select,button,[contenteditable]'))return;if(e.key.toLowerCase()==='b'||e.key.toLowerCase()==='s'){setSide(e.key.toLowerCase()==='b'?'Buy':'Sell');setPrice('');document.querySelector<HTMLInputElement>('.arena-order-fields input')?.focus()}}window.addEventListener('keydown',keydown);return()=>window.removeEventListener('keydown',keydown)},[active,readOnly])
  const selectedPrice=Number(price || (side==='Buy'?view?.market?.book?.asks[0]?.price:view?.market?.book?.bids[0]?.price) || 0)
  const candidate:TradingCommand={kind:'submit',orderId:'11111111-1111-4111-8111-111111111111',side,quantity:Number(quantity),limitPrice:selectedPrice}
  const problem=view?.market?orderProblem(candidate,view.portfolio,view.market.instrumentId):null
  const preview=accountOrderPreview(candidate,view?.market,view?.portfolio)
  const exitGate={active,readOnly,busy,pending:!!pending,stale:!!error,canSubmit:!!navigator.locks}
  const bestQuote=side==='Buy'?view?.market?.book?.asks[0]?.price:view?.market?.book?.bids[0]?.price
  const latestFill=activity?.prints.filter(p=>p.yourSide).at(-1)
  const presence=contactNotice(match.opponentContact,match.serverNowUtc,lobbyStale)
  if(match.forfeiture) return <section className="arena-shell arena-center arena-stage"><span className="arena-mode-label">COMPETITION DECIDED</span><h3>{match.forfeiture.youForfeited?'You forfeited':'Opponent forfeited'}</h3><p>{match.forfeiture.reason==='Abandonment'?'The reconnection window expired.':'A surrender was recorded.'} Trading is closed for both players. Outstanding orders are being reconciled. You can enter a new match once settlement is verified.</p><button type="button" className="button button-secondary" onClick={onExit}>Back to overview</button></section>
  if (match.state === 'Finalizing') return <section className="arena-shell arena-center arena-stage"><span className="arena-spinner"/><h3>Finalizing results</h3><p>Trading is closed. Waiting for server reconciliation and scoring.</p></section>
  if (match.state !== 'Running') return <section className="arena-shell arena-center arena-stage"><span className="arena-mode-label">{match.state === 'Countdown' ? 'MATCH STARTING' : 'MARKET PREPARATION'}</span><h3>{match.state === 'Countdown' ? 'Get ready to trade' : 'Preparing your market'}</h3>{match.state === 'Countdown' ? <Clock deadline={match.countdownEndsAtUtc} serverNow={match.serverNowUtc}/> : <span className="arena-spinner"/>}<p>Both players will enter when the server confirms trading is open.</p><small>Reaching zero does not authorize trades.</small></section>
  return <section className="arena-shell arena-terminal arena-trading"><div className="arena-room-header"><div><span className="arena-mode-label">PVP DUEL</span><h3>Live market</h3><small className={`arena-contact-${presence.tone}`} title="Authenticated Arena contact only; not proof of trading activity">{presence.title}</small></div><div className="arena-timer-group"><small>Time remaining</small><Clock deadline={match.tradingEndsAtUtc} serverNow={match.serverNowUtc}/></div><button type="button" className="button button-secondary" onClick={()=>readOnly?window.close():setExitOpen(true)}>{readOnly?'Close monitor':'Leave match'}</button></div><div className={`arena-contact-notice arena-contact-${presence.tone}`} role="status" aria-live="polite" aria-atomic="true"><strong>{presence.title}</strong><small>{presence.detail}</small></div>
    {exitOpen&&<div className="arena-notice" role="alert"><div><strong>Leave the trading terminal?</strong><p>Open orders remain active during the reconnection window. If your opponent stays connected and you do not return, you may forfeit. Re-enter Arena to choose whether to rejoin.</p></div><button type="button" className="button button-secondary" onClick={()=>setExitOpen(false)}>Stay</button><button type="button" className="button button-primary" disabled={busy} onClick={onExit}>Exit to overview</button>{onSurrender&&<button type="button" className="button button-secondary" disabled={busy||lobbyStale} onClick={()=>{if(window.confirm('Surrender this duel permanently? Your opponent wins by forfeiture. Trading stops and outstanding orders are reconciled before the result is published.'))onSurrender()}}>Surrender</button>}</div>}
    <div className="arena-pro-toolbar"><button type="button" onClick={()=>setLayoutOpen(v=>!v)} aria-expanded={layoutOpen}>Workspace settings</button>{!readOnly&&<button type="button" onClick={()=>{const url=new URL(window.location.href);url.searchParams.set('arenaMonitor','1');url.hash='arena';window.open(url.toString(),'_blank','noopener,noreferrer')}}>Open read-only monitor ↗</button>}<small>{readOnly?'Read-only monitor · no trading commands':'B / S: select side · F: fullscreen · shortcuts never submit orders'}</small></div>
    {layoutOpen&&<div className="arena-pro-toolbar arena-layout-tools"><label>Layout <select value={layout.mode} onChange={e=>{const mode=e.target.value as Layout['mode'];updateLayout({...layout,mode,chartWidth:mode==='chart'?70:mode==='execution'?44:58})}}><option value="standard">Balanced</option><option value="chart">Chart focus</option><option value="execution">Execution focus</option></select></label><label>Chart width <input type="range" min="40" max="75" value={layout.chartWidth} onChange={e=>updateLayout({...layout,chartWidth:Number(e.target.value)})}/>{layout.chartWidth}%</label><label>Chart height <input type="range" min="280" max="700" step="20" value={layout.height} onChange={e=>updateLayout({...layout,height:Number(e.target.value)})}/>{layout.height}px</label><label><input type="checkbox" checked={layout.showVolume} onChange={e=>updateLayout({...layout,showVolume:e.target.checked})}/> Volume</label><button type="button" onClick={()=>updateLayout({...defaultLayout})}>Reset layout</button></div>}
    {!active && <p role="status">Trading service is not enabled for this match.</p>}
    {active && error && <div className="arena-notice" role="alert">{error} · Retrying automatically.</div>}
    {active && !view && !error && <p role="status">Loading market and portfolio…</p>}
    {active && view && <><div className="arena-terminal-grid"><div><span>Reference price {view.market?.instrumentId ?? ''} <FinancialHelp topic="marks"/></span><strong>{view.market ? cash(view.market.referencePrice) : 'Awaiting first quote'}</strong></div><div><span>Available cash <FinancialHelp topic="cash"/></span><strong>{cash(view.portfolio.availableCash)}</strong></div><div><span>Reserved cash <FinancialHelp topic="cash"/></span><strong>{cash(view.portfolio.reservedCash)}</strong></div><div><span>Realized P&amp;L <FinancialHelp topic="realized"/></span><strong>{cash(view.portfolio.realizedPnl)}</strong></div>{view.market && !view.portfolio.optionPositions?.some(p => p.quantity > 0) && view.portfolio.positions.every(p => p.instrumentId === view.market!.instrumentId) && <><div><span>Indicative equity <FinancialHelp topic="equity"/></span><strong>{cash(view.portfolio.cashBalance + view.portfolio.positions.reduce((total,p)=>total+p.quantity*view.market!.referencePrice,0))}</strong></div><div><span>Indicative total P&amp;L <FinancialHelp topic="equity"/></span><strong>{cash(view.portfolio.cashBalance + view.portfolio.positions.reduce((total,p)=>total+p.quantity*view.market!.referencePrice,0)-match.startingCash)}</strong></div></>}</div>
      {view.market && <div className={`arena-trading-grid arena-pro-grid${readOnly?' arena-monitor-grid':''}`} style={{'--chart-share':`${layout.chartWidth}fr`,'--side-share':`${100-layout.chartWidth}fr`} as CSSProperties}><div className="arena-watchlist"><h4>Watchlist</h4><div className="arena-watch-selected" aria-label="Selected instrument"><strong>{view.market.instrumentId}</strong><span>{quote(view.market.referencePrice)}</span><small>Active match instrument</small></div><small>One instrument in this ruleset. Chart, book and order ticket are linked.</small></div><div className="arena-price-line" style={{'--chart-height':`${layout.height}px`} as CSSProperties}><div className="arena-chart-title"><span className="arena-mode-label">REFERENCE MARKET</span><strong>{view.market.instrumentId} <span>{quote(view.market.referencePrice)}</span></strong></div><small>Observed reference price · not an executable quote</small><ArenaProChart points={points} prints={activity?.prints??[]} volumeKnown={!!activity&&!activityError} start={Date.parse(match.startedAtUtc??points[0]?.atUtc??'')} layout={layout} onLayout={updateLayout}/><small>Shared market · chart data and executable quotes are distinct</small><div className="arena-chart-resizer" role="separator" aria-label="Resize chart width" aria-orientation="vertical" aria-valuemin={40} aria-valuemax={75} aria-valuenow={layout.chartWidth} tabIndex={0} onKeyDown={e=>{if(e.key==='ArrowLeft'||e.key==='ArrowRight'){e.preventDefault();updateLayout({...layout,chartWidth:Math.min(75,Math.max(40,layout.chartWidth+(e.key==='ArrowLeft'?-2:2)))})}}} onPointerDown={e=>{e.currentTarget.setPointerCapture(e.pointerId)}} onPointerMove={e=>{if(!e.currentTarget.hasPointerCapture(e.pointerId))return;const grid=e.currentTarget.closest('.arena-pro-grid');if(!grid)return;const rect=grid.getBoundingClientRect();const rail=grid.querySelector('.arena-watchlist')?.getBoundingClientRect().width??120;const width=rect.width-rail;if(width>0)updateLayout({...layout,chartWidth:Math.round(Math.min(75,Math.max(40,(e.clientX-rect.left-rail)/width*100)))})}} /></div>
      <div className="arena-depth"><div className="arena-room-header"><strong>Order book</strong><FinancialHelp topic="orderBook"/><small>{view.market.book ? 'Native exchange snapshot' : 'Liquidity unavailable'}</small></div>
      {view.market.book ? <div className="arena-depth-grid">{(['bids','asks'] as const).map(k=><div key={k}><strong className={k==='bids'?'arena-bid':'arena-ask'}>{k==='bids'?'Bids':'Asks'}</strong><table><thead><tr><th>Price</th><th>Shares</th></tr></thead><tbody>{view.market!.book![k].map(l=><tr key={l.price}><td><button type="button" className="arena-depth-price" disabled={readOnly} onClick={()=>{setSide(k==='bids'?'Sell':'Buy');setPrice(String(l.price))}}>{quote(l.price)}</button></td><td>{l.quantity}</td></tr>)}</tbody></table>{!view.market!.book![k].length&&<small>No resting {k}</small>}</div>)}</div>:<small>Waiting for authenticated liquidity. Reference price is not a quote.</small>}{view.market.book&&<div className="arena-book-spread"><small>Spread <FinancialHelp topic="spread"/></small><strong>{view.market.book.asks.length&&view.market.book.bids.length?quote(view.market.book.asks[0].price-view.market.book.bids[0].price):'—'}</strong></div>}{view.market.book&&<ArenaDepthSummary book={view.market.book}/>}</div>
      <div className="arena-order-entry" hidden={readOnly}><h4>Order ticket <FinancialHelp topic="limitOrder"/></h4><div className="arena-order-sides" data-side={side}><button type="button" className={`button ${side === 'Buy' ? 'button-primary' : 'button-secondary'}`} onClick={() => {setSide('Buy');setPrice('')}}>Buy</button><button type="button" className={`button ${side === 'Sell' ? 'button-primary' : 'button-secondary'}`} onClick={() => {setSide('Sell');setPrice('')}}>Sell</button></div>
        <div className="arena-order-fields"><label>Shares<input aria-label="Shares" type="number" min="1" step="1" value={quantity} onChange={(e: {target: {value: string}}) => setQuantity(e.target.value)}/></label><label>Limit price<input aria-label="Limit price" type="number" min="0.0001" step="0.0001" placeholder={selectedPrice?String(selectedPrice):'Enter limit price'} value={price} onChange={(e: {target: {value: string}}) => setPrice(e.target.value)}/></label></div>
        <div className="arena-pro-toolbar" aria-label="Order size presets">{[25,50,100].map(percent=><button key={percent} type="button" disabled={readOnly||selectedPrice<=0} onClick={()=>{const maximum=side==='Buy'?Math.floor(view.portfolio.availableCash/selectedPrice):(view.portfolio.positions.find(p=>p.instrumentId===view.market!.instrumentId)?.availableShares??0);setQuantity(String(Math.floor(maximum*percent/100)))}}>{percent}%</button>)}</div><small>{side==='Buy'?`Available cash: ${cash(view.portfolio.availableCash)}`:`Available shares: ${view.portfolio.positions.find(p=>p.instrumentId===view.market!.instrumentId)?.availableShares??0}`}</small><small>Estimated notional <FinancialHelp topic="notional"/>: {Number.isFinite(Number(quantity)*selectedPrice)&&selectedPrice>0?cash(Number(quantity)*selectedPrice):'—'}</small>
        <div className="arena-ticket-guidance"><button type="button" className="button button-secondary" disabled={!bestQuote||busy||!!pending||!!error} onClick={()=>setPrice(String(bestQuote))}>Use current {side==='Buy'?'ask':'bid'}</button><small>Price per share in USD. An accepted limit order may remain open. </small>{preview&&<><small>Compatible displayed liquidity: {preview.executable} / {candidate.quantity} requested shares</small><small>Account-eligible execution estimate: {preview.eligible} / {candidate.quantity} shares{preview.problem?' · order blocked':` · ${preview.mayRest} may rest`}</small>{preview.far&&<small className="arena-ask">Limit differs from reference by more than 5%. Check your price.</small>}</>}<small>Snapshot estimate only — liquidity may change before execution. <FinancialHelp topic="preview"/></small></div>
        {side==='Buy'&&<ArenaRiskReward entry={selectedPrice} quantity={Number(quantity)}/>}
        {problem && <small role="status" className="arena-ask">{problem}</small>}
        <button type="button" className="button button-primary" disabled={readOnly || busy || !!pending || !!error || !navigator.locks || !!problem} onClick={() => void execute({...candidate,orderId:crypto.randomUUID()})}>{busy?'Submitting…':'Place'} {side.toLowerCase()} limit order</button>
      </div></div>}
      {view.market&&<ArenaQuantIntelligence key={`quant-${match.matchId}-${view.market.instrumentId}`} market={view.market} points={points} activity={activity?.matchId===match.matchId?activity:null} marketStale={!!error||lobbyStale} activityStale={activityError||lobbyStale} receivedAt={view.receivedAt}/>}
      {!readOnly && pending && <div className="arena-notice" role="status">Saved {pending.kind} command · checking durable outcome. {pending.kind==='submit'?`${pending.side} ${pending.quantity} @ ${quote(pending.limitPrice)}. `:''}<button type="button" className="button button-secondary" disabled={busy} onClick={() => void execute()}>Retry same command</button></div>}
      {!readOnly && message && <p role="status">{message}</p>}
      {latestFill&&!activityError&&<p role="status">Latest settled fill: {latestFill.yourSide} {latestFill.quantity} × {quote(latestFill.price)} · {new Date(latestFill.atUtc).toISOString().slice(11,23)} UTC</p>}
      <div className="arena-pro-toolbar arena-ledger-tabs" role="group" aria-label="Trading history">{(['positions','orders','tape'] as const).map(t=><button type="button" key={t} aria-pressed={ledger===t} onClick={()=>setLedger(t)}>{t==='tape'?'Time & sales':t==='positions'?'Positions':'Orders'}</button>)}</div><div className="arena-ledgers arena-ledger-pro"><div className="arena-order-list" hidden={ledger!=='positions'}><h3>Positions <FinancialHelp topic="position"/></h3><table><thead><tr><th>Instrument</th><th>Owned <FinancialHelp topic="stocks"/></th><th>Available <FinancialHelp topic="notional"/></th><th>Reserved <FinancialHelp topic="notional"/></th><th>Avg entry <FinancialHelp topic="basis"/></th><th>Reference value <FinancialHelp topic="marks"/></th><th>Unrealized P&amp;L <FinancialHelp topic="unrealized"/></th><th>Action</th></tr></thead><tbody>{view.portfolio.positions.map(p => {const exit=prepareExitDraft(p,view.market,exitGate);const valuation=indicativePosition(p,view.market);return <tr key={p.instrumentId}><td>{p.instrumentId}</td><td>{p.quantity}</td><td>{p.availableShares}</td><td>{p.reservedShares}</td><td>{valuation?.average!=null?quote(valuation.average):'—'}</td><td>{valuation?cash(valuation.marketValue):'—'}</td><td>{valuation?cash(valuation.unrealized):'—'}</td><td>{!readOnly&&<div className="arena-exit-action"><button type="button" className="button button-secondary" disabled={!exit.draft} aria-describedby={`arena-exit-${p.instrumentId}`} onClick={()=>{if(!exit.draft)return;setSide(exit.draft.side);setQuantity(exit.draft.quantity);setPrice(exit.draft.price);setMessage('Exit ticket prepared. Review the limit price and confirm SELL.');document.querySelector('.arena-order-entry')?.scrollIntoView({block:'nearest'});document.querySelector<HTMLInputElement>('.arena-order-fields input')?.focus({preventScroll:true})}}>Prepare exit</button><small id={`arena-exit-${p.instrumentId}`}>{exit.reason??'Prepare a sell limit order. No trade is submitted.'}</small></div>}</td></tr>})}</tbody></table>{!view.portfolio.positions.length && <p>No stock positions yet.</p>}<OptionHoldings rows={view.portfolio.optionPositions} marketValue={view.portfolio.optionMarketValue} currency={view.portfolio.currency} competition /></div>
      <div className="arena-order-list" hidden={ledger!=='orders'}><h3>Orders <FinancialHelp topic="orders"/></h3>{!readOnly&&<ArenaOrderActions orders={view.orders} disabled={!active||busy||!!pending||!!error||!navigator.locks} onCancel={ids=>void execute(undefined,ids)}/>}<div className="arena-pro-toolbar" role="group" aria-label="Order filter">{(['all','working','terminal'] as const).map(f=><button type="button" key={f} aria-pressed={orderFilter===f} onClick={()=>setOrderFilter(f)}>{f==='all'?'All':f==='working'?'Working / pending':'Terminal'}</button>)}</div><table><thead><tr><th>Side</th><th>Limit <FinancialHelp topic="limitOrder"/></th><th>Filled / Qty <FinancialHelp topic="orders"/></th><th>Status</th><th>Action</th></tr></thead><tbody>{view.orders.filter(o=>orderFilter==='all'||(orderFilter==='working')===(!o.submissionReconciled||o.reservationStatus==='Active'||!!o.cancellationCommandId&&!o.cancellationReconciled)).map(o => <tr key={o.orderId}><td>{o.side}</td><td>{quote(o.limitPrice)}</td><td>{o.filledQuantity} / {o.quantity}</td><td>{orderStatus(o)}</td><td>{o.reservationStatus === 'Active' && o.remainingQuantity > 0 && o.submissionState==='Accepted' && o.submissionReconciled && <button type="button" className="button button-secondary" disabled={readOnly || !active || busy || !!pending || !!error || !navigator.locks} onClick={() => void execute({kind:'cancel',orderId:o.orderId,commandId:o.cancellationCommandId ?? crypto.randomUUID()})}>Cancel</button>}{!readOnly&&replacementDraft(o)&&<button type="button" className="button button-secondary" disabled={!active||busy||!!pending||!!error||!navigator.locks} onClick={()=>copyReplacement(o)}>Prepare replacement</button>}</td></tr>)}</tbody></table>{!view.orders.length && <p>No orders yet.</p>}</div><div className="arena-order-list" hidden={ledger!=='tape'}><h3>Time &amp; sales <FinancialHelp topic="chart"/></h3><small>{activityError?'Execution feed unavailable or stale.': 'Settled native executions · latest first'}</small><table><thead><tr><th>Time (UTC)</th><th>Price</th><th>Shares</th><th>Your action</th></tr></thead><tbody>{[...(activity?.prints??[])].reverse().slice(0,100).map(f=><tr key={f.sequence}><td>{new Date(f.atUtc).toISOString().slice(11,23)}</td><td>{quote(f.price)}</td><td>{f.quantity}</td><td>{f.yourSide??'Market trade'}</td></tr>)}</tbody></table>{!activity?.prints.length&&<p>No verified prints yet.</p>}</div></div></>}
    <small>Limit orders only. The server checks available virtual assets and the trading deadline. The native exchange determines fills.</small>
  </section>
}

function PriceChart({ points,labels,equity=false }: { points: number[];labels?: string[];equity?:boolean }) {
  if (points.length < 2) return <small>Collecting market observations…</small>
  const min = Math.min(...points), max = Math.max(...points), pad = Math.max((max - min) * .09, .005)
  const low = min - pad, high = max + pad, range = high - low
  const time=labels?.map(Date.parse), first=time?.[0]??0, last=time?.[time.length-1]??0
  const timed = !!time && time.length === points.length && time.every(Number.isFinite) && last > first
  const x=(i:number)=>timed && time?10+(time[i]-first)*520/(last-first):10+i*520/(points.length-1)
  const y=(p:number)=>202-(p-low)*184/range
  const line=points.map((p,i)=>`${i?'L':'M'}${x(i)},${y(p)}`).join(' ')
  return <svg className="arena-price-chart" viewBox="0 0 640 234" role="img" aria-label={equity ? 'Settled equity trajectory' : 'Observed reference price history'}>
    {Array.from({length:5},(_,i)=>low+i*range/4).map(p=><g key={p}><path d={`M10 ${y(p)}H530`} stroke="currentColor" opacity=".16"/><text x="540" y={y(p)+4} fontSize="12" fill="currentColor">{equity?cash(p):quote(p)}</text></g>)}
    <path d={`${line} L530,202 L10,202 Z`} fill="currentColor" opacity=".07"/><path d={line} stroke="currentColor" strokeWidth="1.6" fill="none" vectorEffect="non-scaling-stroke"/>
    {timed&&<><text x="10" y="225" fontSize="12" fill="currentColor">{new Date(first).toLocaleTimeString()}</text><text x="530" y="225" textAnchor="end" fontSize="12" fill="currentColor">{new Date(last).toLocaleTimeString()}</text></>}
  </svg>
}
export function ArenaResultStage({matchId}: {matchId: string}) {
  const [result,setResult] = useState<ArenaResult | null>(null)
  const [error,setError] = useState('')
  useEffect(() => {
    const c = new AbortController(); let timer: ReturnType<typeof setTimeout> | undefined
    async function read() { try { const next = await readResult(matchId, AbortSignal.any([c.signal, AbortSignal.timeout(8000)])); if (!c.signal.aborted) {setResult(next);setError('')} } catch (e) { if (!c.signal.aborted) {setError(lobbyError(e));timer=setTimeout(read,2000)} } }
    void read(); return () => {c.abort();clearTimeout(timer)}
  },[matchId])
  if (!result) return <div role="status">{error || 'Loading final results…'}</div>
  return <div className="arena-result" data-outcome={result.outcome}>
    <div className="arena-result-summary"><div className="arena-result-title"><span className="arena-mode-label">FINAL RESULT</span><h3>{forfeitResultTitle(result.outcome,result.forfeiture)}</h3><p>{result.forfeiture?(result.forfeiture.youForfeited?'You forfeited.':'Your opponent forfeited.')+' '+(result.forfeiture.reason==='Abandonment'?'Reconnection window expired.':'Surrender recorded.')+' Financial equity is reported independently.':'Final portfolio equity determines the outcome.'}</p></div><div className="arena-result-versus"><div><span>Your final equity <FinancialHelp topic="equity"/></span><strong>{cash(result.score.finalEquity)}</strong></div><span className="arena-vs">VS</span><div><span>Opponent equity <FinancialHelp topic="equity"/></span><strong>{cash(result.opponent.finalEquity)}</strong></div></div></div>
    <div className="arena-terminal-grid arena-result-metrics"><div><span>Your P&amp;L <FinancialHelp topic="equity"/></span><strong>{cash(result.score.totalPnl)}</strong></div><div><span>Return <FinancialHelp topic="return"/></span><strong>{formatReturn(result.score.returnFraction)}</strong></div><div><span>Maximum drawdown <FinancialHelp topic="drawdown"/></span><strong>{formatReturn(result.metrics.maximumDrawdown)}</strong></div><div><span>Period Sharpe (not annualized) <FinancialHelp topic="sharpe"/></span><strong>{result.metrics.periodSharpe?.toFixed(3) ?? '—'}</strong></div></div>
    <div className="arena-result-chart"><h4>Settled equity trajectory <FinancialHelp topic="equity"/></h4><PriceChart points={result.equity.map(p=>p.equity)} labels={result.equity.map(p=>p.atUtc)} equity/></div><ArenaPostAnalysis result={result}/>
  </div>
}

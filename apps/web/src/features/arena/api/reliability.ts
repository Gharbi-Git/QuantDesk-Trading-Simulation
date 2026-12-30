import { ArenaHttpError } from './lobbyApi'
import { sendCommand, validCommand, orderProblem } from './tradingView'
import type { ArenaMarket, ArenaOrder, ArenaPortfolio, TradingCommand } from './tradingView'
export const isMarketBusy = (e: unknown) => e instanceof ArenaHttpError && e.status===409 && e.code==='market_busy_before_admission'
// Only explicit pre-admission lock timeouts are automatically replayed. No retry
// of unknown transport outcomes, arbitrary conflicts, or changed command payloads.
export async function sendWithBusyRetry(match: string, command: TradingCommand, signal: AbortSignal, send=sendCommand, delay=wait) {
  for(let attempt=0;;attempt++) {
    signal.throwIfAborted()
    try { return await send(match,command,signal) }
    catch(e) { if(!isMarketBusy(e)||attempt>=2) throw e; await delay(350*(attempt+1),signal) }
  }
}
function wait(ms:number,signal:AbortSignal):Promise<void> {
  return new Promise((resolve,reject)=>{
    if(signal.aborted){reject(signal.reason);return}
    const abort=()=>{clearTimeout(timer);reject(signal.reason)}
    const timer=setTimeout(()=>{signal.removeEventListener('abort',abort);resolve()},ms)
    signal.addEventListener('abort',abort,{once:true})
  })
}
export function orderPreview(c:TradingCommand,market:ArenaMarket|null|undefined){
  if(c.kind!=='submit'||!validCommand(c)||!market?.book)return null
  const levels=c.side==='Buy'?market.book.asks:market.book.bids
  let remaining=c.quantity,notional=0
  for(const l of levels){if(c.side==='Buy'?l.price>c.limitPrice:l.price<c.limitPrice)continue;const q=Math.min(remaining,l.quantity);remaining-=q;notional+=q*l.price;if(!remaining)break}
  return { best:levels[0]?.price??null, executable:c.quantity-remaining, remaining, notional, far:Math.abs(c.limitPrice/market.referencePrice-1)>.05 }
}
export function orderStatus(o:ArenaOrder):string {
  if(!o.submissionReconciled)return 'Confirming submission'
  if(o.submissionState==='Rejected')return 'Rejected'
  if(o.reservationStatus==='Filled')return 'Filled'
  if(o.reservationStatus==='Released')return o.cancellationReconciled&&o.cancellationState==='Accepted'?'Cancelled':'Released'
  if(o.cancellationCommandId&&!o.cancellationReconciled)return 'Confirming cancellation'
  return o.filledQuantity>0?'Partially filled':'Open'
}
export function contactStatus(last:string|null|undefined,serverNow:string|undefined):string {
  const age=Date.parse(serverNow??'')-Date.parse(last??'')
  return !Number.isFinite(age)?'Opponent contact unknown':age>=0&&age<=10000?'Opponent recently active':'Opponent contact delayed'
}
export function formatReturn(fraction:number):string {
  const n=fraction*100;return (Math.abs(n)<.00005?0:n).toFixed(4)+'%'
}

// Admission checks the entire requested order, not just the quantity that can fill now.
// Do not describe liquidity as executable for an order that the account cannot afford.
export function accountOrderPreview(c:TradingCommand,market:ArenaMarket|null|undefined,portfolio:ArenaPortfolio|null|undefined){
  const depth=orderPreview(c,market)
  if(!depth||!market||!portfolio)return null
  const problem=orderProblem(c,portfolio,market.instrumentId)
  return {...depth,eligible:problem?0:depth.executable,mayRest:problem?0:depth.remaining,problem}
}
type ExitPosition=ArenaPortfolio['positions'][number]
type ExitGate={active:boolean;readOnly:boolean;busy:boolean;pending:boolean;stale:boolean;canSubmit:boolean}
export function prepareExitDraft(position:ExitPosition,market:ArenaMarket|null|undefined,gate:ExitGate):
  {reason:string;draft:null}|{reason:null;draft:{side:'Sell';quantity:string;price:string}} {
  const blocked=(reason:string)=>({reason,draft:null})
  if(!gate.active||gate.readOnly)return blocked('Trading is not available in this view.')
  if(position.quantity<=0)return blocked('No open position to exit.')
  if(!Number.isSafeInteger(position.availableShares)||position.availableShares<=0)return blocked('No available shares. Check existing sell orders and reservations.')
  if(gate.busy)return blocked('A trading command is in progress.')
  if(gate.pending)return blocked('Resolve the saved trading command first.')
  if(gate.stale)return blocked('Waiting for a fresh trading snapshot.')
  if(!gate.canSubmit)return blocked('This browser cannot safely submit trading commands.')
  if(!market||position.instrumentId!==market.instrumentId)return blocked('The position is not in the active market.')
  const bid=market.book?.bids[0]?.price
  if(bid===undefined||!Number.isFinite(bid)||bid<=0)return blocked('No current bid. Wait for executable liquidity.')
  const quantity=Math.min(position.availableShares,100000)
  if(!validCommand({kind:'submit',orderId:'11111111-1111-4111-8111-111111111111',side:'Sell',quantity,limitPrice:bid}))return blocked('Current quote is outside supported order limits.')
  return {reason:null,draft:{side:'Sell',quantity:String(quantity),price:String(bid)}}
}

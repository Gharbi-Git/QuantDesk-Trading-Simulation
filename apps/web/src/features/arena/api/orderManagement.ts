import {isUuid} from './lobbyApi'
import {validCommand} from './tradingView'
import type {ArenaOrder,TradingCommand,TradingDecision} from './tradingView'
export type CancelCommand=Extract<TradingCommand,{kind:'cancel'}>
export type CancelScope='all'|'Buy'|'Sell'
export const MAX_BATCH=64 // current server participant-order admission ceiling per match
function working(o:ArenaOrder){return o.reservationStatus==='Active'&&o.remainingQuantity>0&&o.submissionState==='Accepted'&&o.submissionReconciled}
export function cancellable(o:ArenaOrder):boolean {
 return working(o)&&(!o.cancellationCommandId||!o.cancellationReconciled)
}
export function cancellationTargets(orders:readonly ArenaOrder[],scope:CancelScope):string[]{
 return orders.filter(o=>cancellable(o)&&(scope==='all'||o.side===scope)).map(o=>o.orderId)
}
export function cancellationCommand(o:ArenaOrder,newId:()=>string):CancelCommand {
 if(!cancellable(o))throw new Error('Order is not available for cancellation.')
 const command:CancelCommand={kind:'cancel',orderId:o.orderId,commandId:o.cancellationCommandId??newId()}
 if(!validCommand(command))throw new Error('Invalid cancellation identity.')
 return command
}
export type BatchProgress={total:number;cancelled:number;alreadyTerminal:number;stopped:boolean;reason?:string}
// Caller holds the account/match Web Lock for the whole sequence. Read fresh state
// before every mutation; only the caller persists and sends each individual command.
// Never silently include orders added after confirmation. No atomicity is promised.
export async function cancelBatch(ids:readonly string[],read:()=>Promise<ArenaOrder[]>,send:(c:CancelCommand,recovering:boolean)=>Promise<TradingDecision>,signal:AbortSignal,newId=()=>crypto.randomUUID(),onProgress:(p:BatchProgress)=>void=()=>{}):Promise<BatchProgress>{
 if(!ids.length||ids.length>MAX_BATCH||new Set(ids).size!==ids.length||!ids.every(isUuid))throw new Error('Invalid cancellation selection.')
 let result:BatchProgress={total:ids.length,cancelled:0,alreadyTerminal:0,stopped:false}
 const stop=(reason:string)=>({...result,stopped:true,reason})
 for(const id of ids){
  signal.throwIfAborted()
  const orders=await read();signal.throwIfAborted()
  const order=orders.find(o=>o.orderId===id)
  if(!order)return stop('Selected order is missing from the authenticated snapshot.')
  if(order.submissionReconciled&&(!order.cancellationCommandId||order.cancellationReconciled)&&['Filled','Released'].includes(order.reservationStatus)){
   result={...result,alreadyTerminal:result.alreadyTerminal+1};onProgress(result);continue
  }
  if(!cancellable(order))return stop('Selected order is not safely cancellable. Inspect its current status.')
  const command=cancellationCommand(order,newId)
  const decision=await send(command,!!order.cancellationCommandId)
  if(decision.orderId!==id||decision.commandId!==command.commandId)return stop('Cancellation response did not match its command.')
  if(!decision.reconciled)return stop('Cancellation outcome is not financially reconciled. Recover the saved command first.')
  if(decision.decision!=='Accepted')return stop('Exchange rejected cancellation. Inspect the order before continuing.')
  result={...result,cancelled:result.cancelled+1};onProgress(result)
 }
 return result
}
// Cancel/replace is explicitly two actions. Only the released, unfilled remainder
// may be copied into a new draft. No new order ID is generated here.
export function replacementDraft(o:ArenaOrder):{side:'Buy'|'Sell';quantity:string;price:string}|null{
 if(o.reservationStatus!=='Released'||o.submissionState!=='Accepted'||!o.submissionReconciled||!o.cancellationCommandId||!o.cancellationReconciled||o.cancellationState!=='Accepted'||(o.side!=='Buy'&&o.side!=='Sell'))return null
 if(!Number.isSafeInteger(o.quantity)||!Number.isSafeInteger(o.filledQuantity)||o.filledQuantity<0)return null
 const qty=o.quantity-o.filledQuantity
 if(!validCommand({kind:'submit',orderId:o.orderId,side:o.side,quantity:qty,limitPrice:o.limitPrice}))return null
 return {side:o.side,quantity:String(qty),price:String(o.limitPrice)}
}

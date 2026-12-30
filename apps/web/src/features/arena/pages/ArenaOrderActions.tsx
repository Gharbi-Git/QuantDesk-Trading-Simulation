import {FinancialHelp} from '../../education/FinancialHelp'
import {useId,useRef,useState} from 'react'
import type {ArenaOrder} from '../api/tradingView'
import {cancellationTargets} from '../api/orderManagement'
import type {CancelScope} from '../api/orderManagement'
export function ArenaOrderActions({orders,disabled,onCancel}:{orders:ArenaOrder[];disabled:boolean;onCancel:(ids:string[])=>void}){
 const dialog=useRef<HTMLDialogElement>(null),id=useId()
 const [selection,setSelection]=useState<{scope:CancelScope;ids:string[]}|null>(null)
 function prepare(scope:CancelScope){const ids=cancellationTargets(orders,scope);if(disabled||!ids.length)return;setSelection({scope,ids});dialog.current?.showModal()}
 return <div className="arena-order-management"><div className="arena-pro-toolbar" role="group" aria-label="Bulk cancellation"><span>Cancel working orders <FinancialHelp topic="bulkCancel"/></span>{(['all','Buy','Sell'] as const).map(scope=><button key={scope} type="button" disabled={disabled||!cancellationTargets(orders,scope).length} onClick={()=>prepare(scope)}>{scope==='all'?'Cancel all':scope==='Buy'?'Cancel buys':'Cancel sells'} ({cancellationTargets(orders,scope).length})</button>)}</div><small>Only your accepted working orders. Each cancellation is individually reconciled.</small><dialog ref={dialog} className="arena-info-dialog" aria-labelledby={id}><div className="arena-info-inner"><h3 id={id}>Confirm cancellation</h3>{selection&&<><p>Cancel {selection.ids.length} selected {selection.scope==='all'?'working':selection.scope.toLowerCase()} order(s)?</p><p>Orders may fill while this operation runs. Completed fills are never reversed. The sequence stops on an uncertain or rejected result. This is not an atomic exchange batch.</p></>}<div className="arena-pro-toolbar"><button autoFocus type="button" className="button button-secondary" onClick={()=>dialog.current?.close()}>Keep orders</button><button type="button" className="button button-primary" disabled={disabled||!selection} onClick={()=>{dialog.current?.close();if(selection&&!disabled)onCancel(selection.ids);setSelection(null)}}>Confirm cancel</button></div></div></dialog></div>
}

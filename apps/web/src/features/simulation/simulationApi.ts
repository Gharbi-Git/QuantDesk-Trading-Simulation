export type CaseDefinition = { id:string; name:string; objective:string; steps:number; maxMoveTicks:number; targetShares:number }
export type SessionItem = { id:string; caseId:string; mode:string; state:string; version:number; isHost:boolean; updatedAtUtc:string }
export type SimOrder = { id:string; side:'Buy'|'Sell'; price:number; quantity:number; filled:number; open:number; policy:string; status:string; step:number }
export type SimAccount = { cash:number; reservedCash:number; availableCash:number; shares:number; reservedShares:number; availableShares:number; costBasis:number; averageCost:number; realizedPnl:number; unrealizedPnl:number; equity:number; totalPnl:number; peakShares:number; boughtShares:number; averageBuyPrice:number|null; soldShares:number }
export type Depth = {price:number;quantity:number}
export type Tape = {sequence:number;step:number;price:number;quantity:number}
export type SimCandle = {step:number;open:number;high:number;low:number;close:number;volume:number}
export type Session = { id:string; caseId:string; name:string; objective:string; mode:string; seed:number; state:'Waiting'|'Running'|'Paused'|'Completed'; version:number; step:number; totalSteps:number; simulatedMinutes:number; isHost:boolean; participants:number; reference:number; startingCash:number; account:SimAccount; bids:Depth[]; asks:Depth[]; orders:SimOrder[]; tape:Tape[]; executions:(Tape & {side:string;orderId:string})[]; history:{step:number;price:number}[]; targetShares:number; instrument:string; currency:string; secondsPerStep:number; nextStepUtc:string|null; modelVersion:string; candles:SimCandle[] }
export type Command = { requestId:string; expectedVersion:number; action:string; side?:'Buy'|'Sell'; quantity?:number; price?:number; policy?:'Limit'|'ProtectedMarket'; orderId?:string; clockSeconds?:number }
export class SimulationHttpError extends Error { constructor(public status:number,message:string){super(message)} }
async function request<T>(url:string, body?:unknown):Promise<T> {
  let headers:Record<string,string>={}
  if(body!==undefined){
    const token=await fetch('/api/auth/csrf',{credentials:'same-origin',cache:'no-store'})
    if(!token.ok)throw new SimulationHttpError(token.status,'Session token unavailable. Sign in again.')
    const data=await token.json() as {csrfToken?:string}
    if(!data.csrfToken)throw new Error('Session token unavailable.')
    headers={'Content-Type':'application/json','X-CSRF-TOKEN':data.csrfToken}
  }
  const res=await fetch('/api/simulation'+url,{credentials:'same-origin',cache:'no-store',method:body===undefined?'GET':'POST',headers,body:body===undefined?undefined:JSON.stringify(body)})
  if(!res.ok){let error=`Simulation request failed (${res.status}).`; try{const data=await res.json() as {error?:string};if(data.error)error=data.error}catch{/* no JSON */}throw new SimulationHttpError(res.status,error)}
  return await res.json() as T
}
export const simulationApi={
  cases:()=>request<{cases:CaseDefinition[];nativeReady:boolean}>('/cases'),
  list:()=>request<SessionItem[]>('/sessions'),
  create:(body:{requestId:string;caseId:string;mode:string;seed:number;initialCash?:number;totalSteps?:number;secondsPerStep?:number;model?:string})=>request<Session>('/sessions',body),
  join:(id:string)=>request<Session>(`/sessions/${encodeURIComponent(id)}/join`,{}),
  read:(id:string)=>request<Session>(`/sessions/${encodeURIComponent(id)}`),
  command:(id:string,body:Command)=>request<Session>(`/sessions/${encodeURIComponent(id)}/commands`,body),
}
export const money=(v:number)=>v.toLocaleString('en-US',{style:'currency',currency:'USD',minimumFractionDigits:2,maximumFractionDigits:2})
export const percent=(v:number)=>`${v>=0?'+':''}${v.toFixed(2)}%`
export function validTicket(qty:string,price:string){const q=Number(qty),p=Number(price);return qty.trim()!==''&&price.trim()!==''&&Number.isInteger(q)&&q>=1&&q<=1000&&Number.isFinite(p)&&p>=.01&&p<=10000&&Math.abs(p*100-Math.round(p*100))<1e-7}

// Compare integer cents, not binary floating-point money.
export function ticketError(side:'Buy'|'Sell',qty:string,price:string,account:Pick<SimAccount,'availableCash'|'availableShares'>,policy:'Limit'|'ProtectedMarket',opposite:Depth[]):string {
  if(!validTicket(qty,price))return 'Enter 1–1,000 whole shares and a price from $0.01 to $10,000.00 with at most two decimals.'
  const q=Number(qty),p=Math.round(Number(price)*100)
  if(side==='Sell'&&q>account.availableShares)return `Cannot sell ${q} shares. Only ${account.availableShares} available (short selling is disabled).`
  if(side==='Buy'&&q*p>Math.round(account.availableCash*100))return `Insufficient available cash. Required ${money(q*p/100)}; available ${money(account.availableCash)}.`
  if(policy==='ProtectedMarket'&&!opposite.some(d=>d.quantity>0&&(side==='Buy'?Math.round(d.price*100)<=p:Math.round(d.price*100)>=p)))return 'No displayed liquidity within this price protection. Use a current executable cap or floor.'
  return ''
}
export function sessionFromHash(hash:string):string|null {
  return /^#simulation\/([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})$/i.exec(hash)?.[1]??null
}
export function validConfiguration(capital:string,steps:string,seconds:string,model:string):boolean {
  const c=Number(capital),n=Number(steps)
  return capital.trim()!==''&&steps.trim()!==''&&Number.isFinite(c)&&c>=100&&c<=1000000&&Math.abs(c*100-Math.round(c*100))<1e-6&&Number.isInteger(n)&&n>=5&&n<=60&&['0','5','10','15','30','60'].includes(seconds)&&['bounded-walk-v1','gbm-v1','log-ou-v1'].includes(model)
}

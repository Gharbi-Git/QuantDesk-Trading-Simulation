import type { CaseDefinition, Session, SessionItem } from './simulationApi'
import { validConfiguration, sessionFromHash } from './simulationApi'

export type StudioView = 'launch' | 'history' | 'reports'
export function studioViewFromHash(hash:string):StudioView {
  return hash==='#simulation/history'?'history':hash==='#simulation/reports'?'reports':'launch'
}
export const studioHash=(view:StudioView)=>view==='launch'?'#simulation':`#simulation/${view}`
export const validInvite=(value:string)=>sessionFromHash(`#simulation/${value.trim()}`)!==null
export const scenarioNames:Record<string,string>={directional:'Portfolio growth',inventory:'Risk & inventory control',execution:'Execution quality'}
export const scenarioName=(id:string,fallback?:string)=>scenarioNames[id]??fallback??id
export function scenarioInfo(c:CaseDefinition) {
  if(c.id==='directional')return {tag:'Investment decisions',goal:'Build a long-only position and decide when to buy, hold or sell.',measure:'Final equity, total return and realized / unrealized P&L.',tip:'Balance your exposure and available cash. There is no guaranteed positive return.'}
  if(c.id==='inventory')return {tag:'Exposure discipline',goal:'Manage holdings in a more volatile synthetic market.',measure:`Peak inventory versus the ${c.targetShares}-share illustrative limit, plus final P&L.`,tip:'Watch your maximum holdings. The inventory objective is advisory, not an automatic penalty.'}
  if(c.id==='execution')return {tag:'Order execution',goal:`Acquire ${c.targetShares} shares through the order book.`,measure:'Gross purchases toward target and average buy price versus the $100 opening reference.',tip:'Gross buys are not net holdings. Completion alone does not guarantee a good execution price.'}
  return {tag:'Financial case',goal:c.objective,measure:'Review the recorded financial results.',tip:'Read the case objective before starting.'}
}
export type Setup={caseId:string;mode:'Solo'|'Shared';capital:string;steps:string;seconds:string;model:string;seed:string;chartMode:'Candles'|'Reference';chartInterval:number;chartIndicator:'Off'|'SMA'|'EMA'}
export const initialSetup:Setup={caseId:'directional',mode:'Solo',capital:'10000',steps:'30',seconds:'5',model:'bounded-walk-v1',seed:'42',chartMode:'Candles',chartInterval:1,chartIndicator:'Off'}
export const validSeed=(seed:string)=>seed.trim()!==''&&Number.isInteger(Number(seed))&&Number(seed)>=0&&Number(seed)<=2147483647
export const validSetup=(s:Setup,cases:CaseDefinition[])=>cases.some(c=>c.id===s.caseId)&&['Solo','Shared'].includes(s.mode)&&validSeed(s.seed)&&validConfiguration(s.capital,s.steps,s.seconds,s.model)&&['Candles','Reference'].includes(s.chartMode)&&[1,5,10].includes(s.chartInterval)&&['Off','SMA','EMA'].includes(s.chartIndicator)
export const modelName=(value:string)=>value==='gbm-v1'?'Geometric Brownian motion':value==='log-ou-v1'?'Log-price mean reversion':value==='bounded-walk-v1'?'Bounded random walk':value
export const modelExplanation=(value:string)=>value==='gbm-v1'?'Multiplicative price dynamics with random shocks.':value==='log-ou-v1'?'Log-price dynamics tending toward a reference level.':'Incremental random movements within the engine’s price bounds.'
export function durationLabel(steps:string,seconds:string){if(seconds==='0')return 'Manual clock';const s=Number(steps)*Number(seconds);return Number.isFinite(s)&&s>0?`~${Math.floor(s/60)}m ${s%60}s`:'—'}
export function setupFromSession(s:Session,display:Setup):Setup {return {...display,caseId:s.caseId,mode:s.mode==='Shared'?'Shared':'Solo',capital:String(s.startingCash),steps:String(s.totalSteps),seconds:String(s.secondsPerStep),model:s.modelVersion,seed:String(s.seed)}}
export function sortedSessions(items:SessionItem[]){return [...items].sort((a,b)=>Date.parse(b.updatedAtUtc)-Date.parse(a.updatedAtUtc))}
export function sessionCounts(items:SessionItem[]){return {total:items.length,completed:items.filter(i=>i.state==='Completed').length,open:items.filter(i=>i.state!=='Completed').length,shared:items.filter(i=>i.mode==='Shared').length}}
export function filterSessions(items:SessionItem[],cases:CaseDefinition[],query:string,status:string,mode:string,reports=false){const q=query.trim().toLowerCase();return sortedSessions(items).filter(i=>(!reports||i.state==='Completed')&&(status==='All'||i.state===status)&&(mode==='All'||i.mode===mode)&&(!q||[i.id,i.caseId,scenarioName(i.caseId),cases.find(c=>c.id===i.caseId)?.name,i.mode,i.state].some(v=>v?.toLowerCase().includes(q))))}
export const sessionAction=(state:string)=>state==='Completed'?'View report':state==='Waiting'?'Open lobby':state==='Paused'?'Open paused desk':'Open desk'
export function reportMetrics(s:Session){const a=s.account;return {returnPct:s.startingCash>0?100*a.totalPnl/s.startingCash:null,completion:s.caseId==='execution'&&s.targetShares>0?Math.min(100,100*a.boughtShares/s.targetShares):null,priceDifference:s.caseId==='execution'&&a.averageBuyPrice!==null?a.averageBuyPrice-100:null,withinInventory:s.caseId==='inventory'&&s.targetShares>0?a.peakShares<=s.targetShares:null}}

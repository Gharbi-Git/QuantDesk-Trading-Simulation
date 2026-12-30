import type { ArenaMarket, ArenaPortfolio, DepthLevel } from './tradingView'
export function cumulativeDepth(levels:DepthLevel[]){let total=0;return levels.map(l=>({...l,cumulative:total+=l.quantity}))}
export function depthStats(book:NonNullable<ArenaMarket['book']>){
  const bids=cumulativeDepth(book.bids),asks=cumulativeDepth(book.asks),bid=bids.at(-1)?.cumulative??0,ask=asks.at(-1)?.cumulative??0
  const mid=bids.length&&asks.length?(bids[0].price+asks[0].price)/2:null
  return {bids,asks,imbalance:bid+ask?(bid-ask)/(bid+ask):null,mid,spreadBps:mid!==null&&mid>0?(asks[0].price-bids[0].price)/mid*10000:null}
}
export function indicativePosition(position:ArenaPortfolio['positions'][number],market:ArenaMarket|null){
  if(!market||market.instrumentId!==position.instrumentId||!Number.isFinite(position.costBasis)||position.costBasis! < 0||!Number.isSafeInteger(position.quantity)||position.quantity<0)return null
  const marketValue=position.quantity*market.referencePrice
  return {marketValue,average:position.quantity?position.costBasis!/position.quantity:null,unrealized:marketValue-position.costBasis!}
}
export function riskReward(entry:number,stop:number,target:number,quantity:number){
  if(![entry,stop,target,quantity].every(Number.isFinite)||!(stop>0&&stop<entry&&target>entry&&Number.isSafeInteger(quantity)&&quantity>0))return null
  const risk=(entry-stop)*quantity,reward=(target-entry)*quantity
  return {risk,reward,ratio:reward/risk}
}

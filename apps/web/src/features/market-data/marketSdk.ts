import { marketRequest } from './marketApi'
import type { Dataset } from './marketApi'
import type { MarketRunDataset } from '../strategies/api/researchExecutionContracts'

export interface MarketPlan { venue: string; isin: string; from: string; to: string; alias: string }
export interface Attachment { id: string; datasetId: string; datasetVersion: string; alias: string; format: string; logicalFileName: string }
export interface MarketCapabilities { enabled: boolean; automaticAcquisition: boolean; nativeBinding: boolean; maxNativeBytes: number; maxNativeCount: number }
export const prepareQuery='mutation PrepareMarketDataset($input: PrepareMarketDatasetInput!) { prepareMarketDataset(input: $input) }'
export async function prepareMarketDataset(input:{venue:string;isin:string;from:string;to:string;acquireMissing:boolean;allowPartial:boolean;allowMissing:boolean},signal?:AbortSignal) {
  const result=await marketRequest<{data?:{prepareMarketDataset:Dataset};errors?:Array<{message:string;extensions?:{code?:string}}>}>('/api/market/graphql','POST',{
    query:prepareQuery,operationName:'PrepareMarketDataset',variables:{input}
  },signal)
  if(result.errors?.length || !result.data?.prepareMarketDataset) throw new Error(result.errors?.[0].extensions?.code??'DATASET_PREPARATION_FAILED')
  return result.data.prepareMarketDataset
}
export const attachmentPath=(project:string)=>'/api/research/projects/'+encodeURIComponent(project)+'/dataset-attachments'
export async function prepareMarketRun(project:string,plan:MarketPlan,signal?:AbortSignal):Promise<MarketRunDataset>{
  if(!/^[a-z][a-z0-9_]{0,63}$/.test(plan.alias)||! /^[A-Z0-9]{12}$/.test(plan.isin))throw new Error('Specify a valid dataset alias and ISIN.')
  const d=await prepareMarketDataset({venue:plan.venue,isin:plan.isin,from:plan.from,to:plan.to,acquireMissing:true,allowPartial:false,allowMissing:false},signal)
  if(d.manifest.csvBytes>2*1024*1024)throw new Error('Native transfer limit is 2 MiB total. Split this range.')
  const {items}=await marketRequest<{items:Attachment[]}>(attachmentPath(project),'GET',undefined,signal)
  const existing=items.find(x=>x.alias===plan.alias)
  if(existing&&(existing.datasetId!==d.datasetId||existing.datasetVersion!==d.datasetVersion||existing.format!=='csv'))throw new Error('Dataset alias already identifies another version; choose a new alias.')
  if(!existing) await marketRequest(attachmentPath(project),'POST',{datasetId:d.datasetId,datasetVersion:d.datasetVersion,alias:plan.alias,format:'csv'},signal)
  return {datasetId:d.datasetId,version:d.datasetVersion,alias:plan.alias,format:'csv'}
}

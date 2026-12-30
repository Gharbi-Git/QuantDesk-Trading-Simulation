import { describe, expect, it } from 'vitest'
import { canAcquire, explorerPath, listingKey } from './InstrumentExplorer'
import type { ExplorerCapabilities, ExplorerListing } from './InstrumentExplorer'

const capability:ExplorerCapabilities={resolver:true,logos:false,sync:false,canSync:false,acquisitionVenues:['XETR','XEUR'],resolverMaxResults:100}
const listing:ExplorerListing={venue:'XETR',isin:'DE0007164600',listingId:'1',name:'SAP SE',symbol:'SAP',kind:'Equity',currency:'EUR',expiry:null,strike:null,optionRight:null,status:'Active',source:'xetra-csv-upload',sourceAsOf:'2026-12-29',displayName:null,productCode:null,underlyingIsin:null,contractMultiplier:null,acquisitionSupported:true,catalogued:true,coverageStatus:'NotChecked',logoIsin:'DE0007164600'}
describe('Instrument Explorer',()=>{
  it('encodes search text, filters and pagination',()=>{
    const path=explorerPath({source:'catalog',mode:'name',text:'A&B',venue:'XETR',kind:'Equity'},20,true)
    const p=new URLSearchParams(path.split('?')[1])
    expect(p.get('q')).toBe('A&B')
    expect(p.get('offset')).toBe('20')
    expect(p.get('enrich')).toBe('true')
  })
  it('does not advertise unsupported venue downloads',()=>{
    expect(canAcquire(listing,capability)).toBe(true)
    expect(canAcquire({...listing,venue:'XPAR'},capability)).toBe(false)
    expect(canAcquire({...listing,acquisitionSupported:false},capability)).toBe(false)
  })
  it('keeps listing and currency identity',()=>{
    expect(listingKey(listing)).not.toBe(listingKey({...listing,listingId:'2'}))
    expect(listingKey(listing)).not.toBe(listingKey({...listing,currency:'USD'}))
  })
  it('passes exact ticker and operating MIC to resolver',()=>{
    const path=explorerPath({source:'resolver',mode:'ticker',text:'BRK/B',venue:'XPAR',kind:''},0,false)
    expect(path).toContain('/resolve?')
    expect(new URLSearchParams(path.split('?')[1]).get('q')).toBe('BRK/B')
  })
})

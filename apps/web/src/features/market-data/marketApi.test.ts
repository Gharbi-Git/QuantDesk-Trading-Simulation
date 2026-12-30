import { afterEach, describe, expect, it, vi } from 'vitest'
import { marketRequest, query } from './marketApi'

afterEach(()=>vi.unstubAllGlobals())
describe('market data transport',()=>{
  it('encodes exact query values',()=>expect(query({q:'SAP & SE',offset:0})).toBe('q=SAP+%26+SE&offset=0'))
  it('sends a CSRF token for dataset mutations',async()=>{
    const fake=vi.fn()
      .mockResolvedValueOnce(new Response(JSON.stringify({csrfToken:'fixture'})))
      .mockResolvedValueOnce(new Response(JSON.stringify({ok:true})))
    vi.stubGlobal('fetch',fake)
    await expect(marketRequest('/api/market/datasets','POST',{fixture:1})).resolves.toEqual({ok:true})
    expect(fake.mock.calls[1][1]).toMatchObject({method:'POST',credentials:'include',headers:{'X-CSRF-TOKEN':'fixture','Content-Type':'application/json'}})
  })
  it('does not silently accept unauthorized dataset access',async()=>{
    vi.stubGlobal('fetch',vi.fn().mockResolvedValue(new Response(JSON.stringify({code:'MARKET_DATA_NOT_AUTHORIZED'}),{status:403})))
    await expect(marketRequest('/api/market/datasets')).rejects.toThrow('MARKET_DATA_NOT_AUTHORIZED')
  })
})

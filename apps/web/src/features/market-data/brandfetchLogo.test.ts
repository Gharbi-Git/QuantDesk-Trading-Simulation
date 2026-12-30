import { describe, expect, it } from 'vitest'
import { brandfetchLogoUrl } from './brandfetchLogo'

describe('Brandfetch logo provider', () => {
  it('builds an exact ISIN logo URL', () => {
    const value = brandfetchLogoUrl(
      'DE0007164600',
      'test-client-id'
    )

    expect(value).not.toBeNull()

    const url = new URL(value!)

    expect(url.origin).toBe('https://cdn.brandfetch.io')
    expect(url.pathname).toBe(
      '/isin/DE0007164600/w/64/h/64/fallback/404/icon.png'
    )
    expect(url.searchParams.get('c')).toBe('test-client-id')
  })

  it('is disabled without a client ID', () => {
    expect(
      brandfetchLogoUrl('DE0007164600', undefined)
    ).toBeNull()
  })

  it('rejects invalid instrument identifiers', () => {
    expect(
      brandfetchLogoUrl('../invalid', 'test-client-id')
    ).toBeNull()

    expect(
      brandfetchLogoUrl(null, 'test-client-id')
    ).toBeNull()
  })

  it('encodes the client ID as a query parameter', () => {
    const value = brandfetchLogoUrl(
      'US0378331005',
      'test&unexpected=value'
    )

    const url = new URL(value!)

    expect(url.searchParams.get('c')).toBe(
      'test&unexpected=value'
    )
    expect(url.searchParams.has('unexpected')).toBe(false)
  })
})
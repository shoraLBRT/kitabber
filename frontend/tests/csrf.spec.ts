import { describe, expect, it } from 'vitest'
import { isCrossOriginWrite, isGuardedPath } from '../server/utils/csrf'

// E17-06 (ADR-0263): a write to the site's own server routes from another origin is refused.
describe('isCrossOriginWrite', () => {
  const host = 'site.example'

  it('lets every read through', () => {
    for (const method of ['GET', 'HEAD', 'OPTIONS'])
      expect(
        isCrossOriginWrite({ method, fetchSite: 'cross-site', origin: 'https://evil.example', host }),
      ).toBe(false)
  })

  it('trusts Sec-Fetch-Site first', () => {
    expect(isCrossOriginWrite({ method: 'POST', fetchSite: 'same-origin', host })).toBe(false)
    expect(isCrossOriginWrite({ method: 'POST', fetchSite: 'none', host })).toBe(false)
    expect(isCrossOriginWrite({ method: 'POST', fetchSite: 'cross-site', host })).toBe(true)
    // A sibling subdomain is the same site but another origin: SameSite=Lax would let its cookie through.
    expect(
      isCrossOriginWrite({ method: 'DELETE', fetchSite: 'same-site', origin: `https://${host}`, host }),
    ).toBe(true)
  })

  it('falls back to Origin for an older browser', () => {
    expect(isCrossOriginWrite({ method: 'PUT', origin: `https://${host}`, host })).toBe(false)
    expect(isCrossOriginWrite({ method: 'PUT', origin: 'https://evil.example', host })).toBe(true)
    expect(isCrossOriginWrite({ method: 'PUT', origin: 'null', host })).toBe(true)
    expect(isCrossOriginWrite({ method: 'PUT', origin: 'not a url', host })).toBe(true)
  })

  it('leaves a request without browser headers alone', () => {
    expect(isCrossOriginWrite({ method: 'POST', host })).toBe(false)
  })
})

describe('isGuardedPath', () => {
  it('guards the BFF and the sign-in routes, not the one-click unsubscription', () => {
    expect(isGuardedPath('/bff/comments')).toBe(true)
    expect(isGuardedPath('/auth/sign-out')).toBe(true)
    expect(isGuardedPath('/unsubscribe')).toBe(false)
    expect(isGuardedPath('/')).toBe(false)
  })
})

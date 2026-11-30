// @vitest-environment node
import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { adminCsp } from '../csp'
import { proxiedPaths } from '../vite.config'

// The panel reaches the API and the provider's token endpoints on its own origin (#160, ADR-0170): Caddy forwards the
// same paths on the stand as `vite preview` forwards in the e2e run, so the policy keeps connect-src 'self'.
describe('same-origin API of the panel', () => {
  it('is forwarded on the stand exactly as in the e2e run', () => {
    const compose = readFileSync(new URL('../../deploy/compose.stage.yaml', import.meta.url), 'utf8')
    const block = compose.slice(compose.indexOf('{$$ADMIN_ADDRESS} {'))
    const matcher = block
      .match(/@api path ([^\n]+)/)![1]!
      .trim()
      .split(/\s+/)
    expect(matcher).toEqual(proxiedPaths.map((p) => (p === '/api' ? '/api/*' : p)))
    expect(block).toMatch(/reverse_proxy @api api:8080/)
  })

  it('needs no other origin to connect to', () => {
    expect(adminCsp).toContain("connect-src 'self'")
  })

  it('registers the panel as the client of the provider on the stand', () => {
    const compose = readFileSync(new URL('../../deploy/compose.stage.yaml', import.meta.url), 'utf8')
    expect(compose).toContain(
      'Identity__Clients__Admin__RedirectUris: https://${ADMIN_ADDRESS:?set in the env file}/auth/callback',
    )
  })
})

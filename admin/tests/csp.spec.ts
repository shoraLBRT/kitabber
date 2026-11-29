// @vitest-environment node
import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'
import { adminCsp } from '../csp'

// The Content-Security-Policy of the admin panel (#497, ADR-0141): the directives the issue asks for, and the same text
// in nginx (the stand) as in csp.ts (vite preview, the e2e run).
describe('admin Content-Security-Policy', () => {
  it('allows only the panel itself', () => {
    for (const directive of [
      "default-src 'self'",
      "script-src 'self'",
      "frame-ancestors 'none'",
      "object-src 'none'",
      "base-uri 'self'",
      "form-action 'self'",
    ])
      expect(adminCsp.split('; ')).toContain(directive)
  })

  it('is what nginx sends', () => {
    const nginx = readFileSync(new URL('../nginx.conf', import.meta.url), 'utf8')
    expect(/add_header Content-Security-Policy "([^"]+)" always;/.exec(nginx)?.[1]).toBe(adminCsp)
  })
})

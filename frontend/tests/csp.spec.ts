import { describe, expect, it } from 'vitest'
import {
  addNonce,
  buildCsp,
  cspHeaderName,
  isFramedBySelf,
  newNonce,
  originOf,
  type CspSettings,
} from '../server/utils/csp'
import { embedFrameOrigins, embedPlayerUrl } from '../utils/embeds'

// The Content-Security-Policy of the site's pages (#497, ADR-0141).
const stand: CspSettings = {
  nonce: 'bm9uY2U=',
  apiBase: '',
  issuer: 'https://site.example.test/',
  imageOrigins: '',
}

function directives(policy: string): Map<string, string[]> {
  return new Map(
    policy.split('; ').map((directive) => {
      const [name, ...sources] = directive.split(' ')
      return [name!, sources]
    }),
  )
}

describe('buildCsp', () => {
  it('allows only the site itself behind the stand proxy, and inline scripts only by the nonce', () => {
    const policy = directives(buildCsp(stand))
    expect(policy.get('default-src')).toEqual(["'self'"])
    expect(policy.get('script-src')).toEqual(["'self'", "'nonce-bm9uY2U='"])
    expect(policy.get('style-src')).toEqual(["'self'", "'unsafe-inline'"])
    expect(policy.get('img-src')).toEqual(["'self'", 'data:', 'blob:'])
    expect(policy.get('connect-src')).toEqual(["'self'"])
    expect(policy.get('media-src')).toEqual(["'self'", 'blob:'])
    expect(policy.get('worker-src')).toEqual(["'self'", 'blob:'])
    expect(policy.get('frame-ancestors')).toEqual(["'none'"])
    expect(policy.get('object-src')).toEqual(["'none'"])
    expect(policy.get('base-uri')).toEqual(["'self'"])
    expect(policy.get('form-action')).toEqual(["'self'", 'https://site.example.test'])
  })

  it('frames only the site itself (the preview of a post) and the players of the embed block', () => {
    expect(directives(buildCsp(stand)).get('frame-src')).toEqual([
      "'self'",
      'https://www.youtube-nocookie.com',
      'https://rutube.ru',
      'https://vk.com',
      'https://t.me',
      'https://player.vimeo.com',
    ])
  })

  it('lets the site frame the preview of a post and nothing else (ADR-0149)', () => {
    expect(directives(buildCsp({ ...stand, framedBySelf: true })).get('frame-ancestors')).toEqual(["'self'"])
    expect(directives(buildCsp({ ...stand, framedBySelf: false })).get('frame-ancestors')).toEqual(["'none'"])
    expect(isFramedBySelf('/write/preview/0195f3a0-0000-7000-8000-0000000000cc')).toBe(true)
    expect(isFramedBySelf('/write/preview/0195f3a0-0000-7000-8000-0000000000cc?v=3')).toBe(true)
    for (const path of [
      '/',
      '/write',
      '/write?draft=1',
      '/u/boris/0195f3a0-x',
      '/write-preview',
      '/bff/post',
    ])
      expect(isFramedBySelf(path)).toBe(false)
  })

  it('adds the API on another origin to calls, the realtime hub, pictures and video', () => {
    const policy = directives(
      buildCsp({
        ...stand,
        apiBase: 'http://127.0.0.1:3102',
        issuer: 'http://127.0.0.1:3101/',
        imageOrigins: 'https://img.example.test/prefix, https://cdn.example.test,not a url',
      }),
    )
    expect(policy.get('connect-src')).toEqual(["'self'", 'http://127.0.0.1:3102', 'ws://127.0.0.1:3102'])
    expect(policy.get('img-src')).toEqual([
      "'self'",
      'data:',
      'blob:',
      'http://127.0.0.1:3102',
      'https://img.example.test',
      'https://cdn.example.test',
    ])
    expect(policy.get('media-src')).toEqual(["'self'", 'blob:', 'http://127.0.0.1:3102'])
    expect(policy.get('form-action')).toEqual(["'self'", 'http://127.0.0.1:3101'])
  })

  it('reaches an HTTPS API over secure WebSockets', () => {
    expect(
      directives(buildCsp({ ...stand, apiBase: 'https://api.example.test/' })).get('connect-src'),
    ).toEqual(["'self'", 'https://api.example.test', 'wss://api.example.test'])
  })
})

describe('the parts of the policy', () => {
  it('takes only http(s) origins', () => {
    expect(originOf('https://a.example.test/path?q=1')).toBe('https://a.example.test')
    expect(originOf('')).toBeNull()
    expect(originOf("'unsafe-eval'")).toBeNull()
    expect(originOf('javascript:alert(1)')).toBeNull()
  })

  it('names the header by the mode', () => {
    expect(cspHeaderName('enforce')).toBe('content-security-policy')
    expect(cspHeaderName('report-only')).toBe('content-security-policy-report-only')
    expect(cspHeaderName('off')).toBeNull()
  })

  it('makes a new nonce of 128 bits every time', () => {
    const nonce = newNonce()
    expect(Buffer.from(nonce, 'base64')).toHaveLength(16)
    expect(newNonce()).not.toBe(nonce)
  })

  it('puts the nonce on every script tag that has none', () => {
    expect(
      addNonce(
        '<script>window.__NUXT__={}</script><script type="application/json" id="__NUXT_DATA__">[]</script>' +
          '<script nonce="x" src="/a.js"></script><scripts>',
        'n',
      ),
    ).toBe(
      '<script nonce="n">window.__NUXT__={}</script>' +
        '<script nonce="n" type="application/json" id="__NUXT_DATA__">[]</script>' +
        '<script nonce="x" src="/a.js"></script><scripts>',
    )
  })

  it('lists the origin of every player of the embed block', () => {
    const players = [
      embedPlayerUrl('youtube', 'dQw4w9WgXcQ'),
      embedPlayerUrl('rutube', 'c0ffee0123456789abcdef0123456789'),
      embedPlayerUrl('vk', '-1_2'),
      embedPlayerUrl('telegram', 'durov/1'),
      embedPlayerUrl('vimeo', '7'),
    ]
    expect(players.map((player) => new URL(player!).origin)).toEqual(embedFrameOrigins)
  })
})

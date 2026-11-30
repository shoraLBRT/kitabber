import { describe, expect, it } from 'vitest'
import type { ProviderApi, TokenResponse } from '../src/api/provider'
import { challengeOf, createSession } from '../src/auth/session'

// The panel's session (#160, ADR-0170): PKCE S256 and state through the provider, tokens in memory only, refresh before
// expiry with rotation, and a sign-out that revokes the refresh token and ends the session at the provider.
const origin = 'https://admin.example.org'

function setup(answers: (TokenResponse | null)[] = []) {
  const store = new Map<string, string>()
  const forms: Record<string, string>[] = []
  const revoked: Record<string, string>[] = []
  const visits: string[] = []
  let clock = 1_000_000
  const provider: ProviderApi = {
    endpoints: async () => ({
      authorization: 'https://example.org/connect/authorize',
      endSession: 'https://example.org/connect/endsession',
    }),
    token: async (form) => {
      forms.push(form)
      return answers.shift() ?? null
    },
    revoke: async (form) => {
      revoked.push(form)
    },
  }
  const session = createSession({
    provider,
    storage: {
      getItem: (k) => store.get(k) ?? null,
      setItem: (k, v) => void store.set(k, v),
      removeItem: (k) => void store.delete(k),
    },
    navigate: (url) => visits.push(url),
    origin,
    now: () => clock,
  })
  return { session, store, forms, revoked, visits, tick: (ms: number) => (clock += ms) }
}

const tokens = (n: number): TokenResponse => ({
  access_token: `access-${n}`,
  refresh_token: `refresh-${n}`,
  id_token: `id-${n}`,
  expires_in: 300,
})

async function signedIn(t: ReturnType<typeof setup>) {
  await t.session.signIn()
  const sent = new URL(t.visits[0]!).searchParams
  const result = await t.session.completeSignIn(`${origin}/auth/callback?code=c1&state=${sent.get('state')}`)
  return { sent, result }
}

describe('admin session', () => {
  it('signs in by the code flow with PKCE S256 and keeps nothing but the verifier until the way back', async () => {
    const t = setup([tokens(1)])
    const { sent, result } = await signedIn(t)

    expect(sent.get('client_id')).toBe('admin')
    expect(sent.get('redirect_uri')).toBe(`${origin}/auth/callback`)
    expect(sent.get('response_type')).toBe('code')
    expect(sent.get('scope')).toBe('openid offline_access')
    expect(sent.get('code_challenge_method')).toBe('S256')
    expect(result).toBe('signed-in')
    const form = t.forms[0]!
    expect(form).toMatchObject({ grant_type: 'authorization_code', code: 'c1', client_id: 'admin' })
    expect(await challengeOf(form.code_verifier!)).toBe(sent.get('code_challenge'))
    expect(t.store.size).toBe(0)
    expect(await t.session.accessToken()).toBe('access-1')
  })

  it('refuses a callback with a foreign state and reports a denied sign-in', async () => {
    const t = setup([tokens(1)])
    await t.session.signIn()
    expect(await t.session.completeSignIn(`${origin}/auth/callback?code=c1&state=forged`)).toBe('failed')
    expect(t.forms).toEqual([])

    await t.session.signIn()
    const state = new URL(t.visits[1]!).searchParams.get('state')
    expect(await t.session.completeSignIn(`${origin}/auth/callback?error=access_denied&state=${state}`)).toBe(
      'access-denied',
    )
    expect(t.session.signedIn).toBe(false)
  })

  it('refreshes once, shortly before the access token expires, and rotates the refresh token', async () => {
    const t = setup([tokens(1), tokens(2), tokens(3)])
    await signedIn(t)
    t.tick(280_000)

    const [a, b] = await Promise.all([t.session.accessToken(), t.session.accessToken()])
    expect([a, b]).toEqual(['access-2', 'access-2'])
    expect(t.forms[1]).toEqual({
      grant_type: 'refresh_token',
      refresh_token: 'refresh-1',
      client_id: 'admin',
    })
    expect(t.forms).toHaveLength(2)

    t.tick(280_000)
    expect(await t.session.accessToken()).toBe('access-3')
    expect(t.forms[2]!.refresh_token).toBe('refresh-2')
  })

  it('ends when the provider refuses the refresh token', async () => {
    const t = setup([tokens(1), null])
    await signedIn(t)
    t.tick(400_000)

    expect(await t.session.accessToken()).toBeNull()
    expect(t.session.signedIn).toBe(false)
  })

  it('signs out: revokes the refresh token and ends the session at the provider', async () => {
    const t = setup([tokens(1)])
    await signedIn(t)

    await t.session.signOut()

    expect(t.revoked).toEqual([{ token: 'refresh-1', token_type_hint: 'refresh_token', client_id: 'admin' }])
    const end = new URL(t.visits.at(-1)!)
    expect(end.origin + end.pathname).toBe('https://example.org/connect/endsession')
    expect(end.searchParams.get('post_logout_redirect_uri')).toBe(`${origin}/`)
    expect(end.searchParams.get('id_token_hint')).toBe('id-1')
    expect(await t.session.accessToken()).toBeNull()
  })
})

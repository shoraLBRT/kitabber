// The admin panel's session (#160, ADR-0170): the panel is a public OpenID Connect client of the platform's provider
// (client `admin`, ADR-0018) that signs in in the browser by the authorization code flow with PKCE S256. Its tokens live
// in this module's memory only — never in localStorage or a cookie — so a reload or a closed tab ends the session and
// a script injected later finds nothing stored. Only the one-time PKCE verifier and state wait in sessionStorage for the
// way back from the provider, and are removed there. The provider keeps the session short: a 5-minute access token,
// a refresh token that ends after an hour unused and rotates on every use, a sign-in no older than 12 hours, and codes
// only for moderators and above.
import type { ProviderApi, ProviderEndpoints, TokenResponse } from '../api/provider'

export const clientId = 'admin'
export const callbackPath = '/auth/callback'
const pendingKey = 'admin.sign-in'
/** Refresh this long before the access token expires, so a request never carries an expired one. */
const refreshMarginMs = 30_000

export interface SessionDeps {
  provider: ProviderApi
  /** Where the PKCE verifier and state wait for the way back (sessionStorage in the browser). */
  storage: Pick<Storage, 'getItem' | 'setItem' | 'removeItem'>
  /** Leaves the page for the provider (location.assign in the browser). */
  navigate: (url: string) => void
  origin: string
  now?: () => number
}

/** How a sign-in came back: signed in, refused by the provider (no right to the panel), or broken. */
export type SignInResult = 'signed-in' | 'access-denied' | 'failed'

interface Tokens {
  access: string
  refresh?: string
  idToken?: string
  expiresAt: number
}

function base64Url(bytes: Uint8Array): string {
  let text = ''
  for (const byte of bytes) text += String.fromCharCode(byte)
  return btoa(text).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')
}

function random(bytes = 32): string {
  return base64Url(crypto.getRandomValues(new Uint8Array(bytes)))
}

/** The S256 code challenge of a verifier (RFC 7636 §4.2). */
export async function challengeOf(verifier: string): Promise<string> {
  const digest = await crypto.subtle.digest('SHA-256', new TextEncoder().encode(verifier))
  return base64Url(new Uint8Array(digest))
}

export function createSession(deps: SessionDeps) {
  const now = deps.now ?? (() => Date.now())
  const redirectUri = deps.origin + callbackPath
  let tokens: Tokens | null = null
  let endpoints: ProviderEndpoints | null = null
  let refreshing: Promise<string | null> | null = null

  const provider = async () => (endpoints ??= await deps.provider.endpoints())

  function keep(response: TokenResponse) {
    tokens = {
      access: response.access_token,
      refresh: response.refresh_token,
      idToken: response.id_token ?? tokens?.idToken,
      expiresAt: now() + response.expires_in * 1000,
    }
  }

  async function refresh(): Promise<string | null> {
    const current = tokens
    if (!current?.refresh) {
      tokens = null
      return null
    }
    const response = await deps.provider.token({
      grant_type: 'refresh_token',
      refresh_token: current.refresh,
      client_id: clientId,
    })
    if (!response) {
      tokens = null
      return null
    }
    keep(response)
    return response.access_token
  }

  return {
    get signedIn() {
      return tokens !== null
    },

    /** Goes to the provider's sign-in; the page comes back to /auth/callback. */
    async signIn(): Promise<void> {
      const verifier = random()
      const state = random(16)
      deps.storage.setItem(pendingKey, JSON.stringify({ verifier, state }))
      const url = new URL((await provider()).authorization)
      url.search = new URLSearchParams({
        client_id: clientId,
        redirect_uri: redirectUri,
        response_type: 'code',
        scope: 'openid offline_access',
        state,
        nonce: random(16),
        code_challenge: await challengeOf(verifier),
        code_challenge_method: 'S256',
      }).toString()
      deps.navigate(url.href)
    },

    /** Finishes the sign-in from the callback address the provider sent the page to. */
    async completeSignIn(callbackUrl: string): Promise<SignInResult> {
      const query = new URL(callbackUrl).searchParams
      const saved = deps.storage.getItem(pendingKey)
      deps.storage.removeItem(pendingKey)
      const pending = saved ? (JSON.parse(saved) as { verifier: string; state: string }) : null
      if (!pending || query.get('state') !== pending.state) return 'failed'
      if (query.get('error') === 'access_denied') return 'access-denied'
      const code = query.get('code')
      if (!code) return 'failed'
      const response = await deps.provider.token({
        grant_type: 'authorization_code',
        code,
        redirect_uri: redirectUri,
        client_id: clientId,
        code_verifier: pending.verifier,
      })
      if (!response) return 'failed'
      keep(response)
      return 'signed-in'
    },

    /** A valid access token, refreshed when it is about to expire; null once the session has ended. */
    async accessToken(): Promise<string | null> {
      if (!tokens) return null
      if (tokens.expiresAt - refreshMarginMs > now()) return tokens.access
      refreshing ??= refresh().finally(() => (refreshing = null))
      return refreshing
    },

    /** Forgets the tokens without leaving the page (the API said the token is no good any more). */
    end() {
      tokens = null
    },

    /** Revokes the refresh token, ends the session at the provider and comes back to the panel's start page. */
    async signOut(): Promise<void> {
      const current = tokens
      tokens = null
      if (current?.refresh) {
        await deps.provider
          .revoke({ token: current.refresh, token_type_hint: 'refresh_token', client_id: clientId })
          .catch(() => undefined)
      }
      const url = new URL((await provider()).endSession)
      const query = new URLSearchParams({ client_id: clientId, post_logout_redirect_uri: deps.origin + '/' })
      if (current?.idToken) query.set('id_token_hint', current.idToken)
      url.search = query.toString()
      deps.navigate(url.href)
    },
  }
}

export type AdminSession = ReturnType<typeof createSession>

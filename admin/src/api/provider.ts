// The OpenID Connect provider as the admin panel talks to it (#160, ADR-0170). These are protocol calls, not the
// platform's REST API, so they are not in the OpenAPI snapshot: the discovery document, the token endpoint and the
// revocation endpoint, all on the panel's own origin (the stand's proxy and `vite preview` forward them to the API),
// so the Content-Security-Policy keeps connect-src 'self'. The panel signs in and out at the provider's own address,
// by navigation, which connect-src does not govern.

/** The addresses the panel navigates to; taken from the discovery document. */
export interface ProviderEndpoints {
  authorization: string
  endSession: string
}

/** A token response of the provider (RFC 6749 §5.1). */
export interface TokenResponse {
  access_token: string
  expires_in: number
  refresh_token?: string
  id_token?: string
}

export interface ProviderApi {
  endpoints(): Promise<ProviderEndpoints>
  /** The tokens for a grant, or null when the provider refuses it (an expired or revoked refresh token). */
  token(form: Record<string, string>): Promise<TokenResponse | null>
  revoke(form: Record<string, string>): Promise<void>
}

const form = (fields: Record<string, string>) => ({
  method: 'POST',
  headers: { 'content-type': 'application/x-www-form-urlencoded' },
  body: new URLSearchParams(fields).toString(),
})

export function createProviderApi(fetcher: typeof fetch = (...args) => fetch(...args)): ProviderApi {
  return {
    async endpoints() {
      const response = await fetcher('/.well-known/openid-configuration')
      if (!response.ok) throw new Error(`discovery: ${response.status}`)
      const document = await response.json()
      return { authorization: document.authorization_endpoint, endSession: document.end_session_endpoint }
    },
    async token(fields) {
      const response = await fetcher('/connect/token', form(fields))
      if (response.status === 400 || response.status === 401) return null
      if (!response.ok) throw new Error(`token: ${response.status}`)
      return (await response.json()) as TokenResponse
    },
    async revoke(fields) {
      await fetcher('/connect/revoke', form(fields))
    },
  }
}

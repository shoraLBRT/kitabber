import type { Appearance } from './utils/account-appearance'
import type { StoredSession } from './utils/oidc'

declare module 'h3' {
  interface H3EventContext {
    /** The signed-in person's session on the server, or null (server/middleware/auth.ts). */
    auth?: StoredSession | null
    /** The signed-in account's theme, reading font and size for the page; `load` asks the API for what the server does
     * not remember (ADR-0210, ADR-0230). */
    readAppearance?: (load: () => Promise<unknown>) => Promise<Partial<Appearance> | null>
    /** The nonce of this page's Content-Security-Policy (server/plugins/csp.ts, ADR-0141). */
    cspNonce?: string
  }
}

export {}

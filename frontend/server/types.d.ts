import type { ThemeChoice } from '../composables/useTheme'
import type { StoredSession } from './utils/oidc'

declare module 'h3' {
  interface H3EventContext {
    /** The signed-in person's session on the server, or null (server/middleware/auth.ts). */
    auth?: StoredSession | null
    /** The signed-in account's theme for the page; `load` asks the API when the server remembers none (ADR-0210). */
    readTheme?: (load: () => Promise<unknown>) => Promise<ThemeChoice | null>
    /** The nonce of this page's Content-Security-Policy (server/plugins/csp.ts, ADR-0141). */
    cspNonce?: string
  }
}

export {}

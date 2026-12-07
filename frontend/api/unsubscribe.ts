// Unsubscribing by the link of a letter, without a sign-in (E12-08, FR-NOTIFY, ADR-0214). The signed token of the link is the
// whole right and goes in the body, so it is in no log of the API's addresses.
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'

/** What a letter belongs to: the letters about notifications or the weekly digest. */
export type MailList = 'notifications' | 'digest'

export interface UnsubscribeApi {
  /** What the link turns off, and whether it is still on; changes nothing. */
  check(token: string): Promise<RegistrationOutcome>
  /** Turns it off; the answer holds the token of the undo. */
  unsubscribe(token: string): Promise<RegistrationOutcome>
  /** Turns back on what the unsubscription turned off, within an hour. */
  undo(token: string): Promise<RegistrationOutcome>
}

export function unsubscribeApi(client: ApiClient): UnsubscribeApi {
  return {
    check: (token) =>
      outcome(() => client.POST('/api/v1/notifications/unsubscribe/check', { body: { token } })),
    unsubscribe: (token) =>
      outcome(() => client.POST('/api/v1/notifications/unsubscribe', { body: { token } })),
    undo: (token) =>
      outcome(() => client.POST('/api/v1/notifications/unsubscribe/undo', { body: { token } })),
  }
}

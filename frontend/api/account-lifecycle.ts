// Freezing and deleting the account in the settings (E03-11, FR-AUTH, ADR-0180): the account's state, freezing and
// unfreezing it, asking to delete it with the fate of the posts and comments, and restoring it within the waiting
// period. The calls need the person's access token, which only the site's server holds (ADR-0018), so the browser goes
// through /bff/account-lifecycle (server/routes/bff/account-lifecycle*.ts).
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'

export type LifecycleOutcome = RegistrationOutcome

/** What happens to the posts and comments when the account is erased. */
export type ContentFate = 'anonymize' | 'delete'

/** GET /api/v1/account/lifecycle. */
export interface AccountLifecycleState {
  frozenAt: string | null
  deletionRequestedAt: string | null
  erasureAt: string | null
  content: ContentFate | null
}

export interface AccountLifecycleApi {
  load(): Promise<LifecycleOutcome>
  freeze(): Promise<LifecycleOutcome>
  unfreeze(): Promise<LifecycleOutcome>
  requestDeletion(content: ContentFate): Promise<LifecycleOutcome>
  restore(): Promise<LifecycleOutcome>
}

/** The API calls with the person's token: the site's server makes them (server/routes/bff). */
export function ownLifecycle(client: ApiClient) {
  return {
    load: () => outcome(() => client.GET('/api/v1/account/lifecycle')),
    freeze: () => outcome(() => client.PUT('/api/v1/account/lifecycle/freeze')),
    unfreeze: () => outcome(() => client.DELETE('/api/v1/account/lifecycle/freeze')),
    requestDeletion: (content: string | null) =>
      outcome(() => client.PUT('/api/v1/account/lifecycle/deletion', { body: { content } })),
    restore: () => outcome(() => client.DELETE('/api/v1/account/lifecycle/deletion')),
  }
}

async function bff(path: string, method: 'GET' | 'PUT' | 'DELETE', body?: object): Promise<LifecycleOutcome> {
  try {
    const response = await $fetch.raw(path, { method, body, ignoreResponseError: true })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function accountLifecycleApi(): AccountLifecycleApi {
  return {
    load: () => bff('/bff/account-lifecycle', 'GET'),
    freeze: () => bff('/bff/account-lifecycle/freeze', 'PUT'),
    unfreeze: () => bff('/bff/account-lifecycle/freeze', 'DELETE'),
    requestDeletion: (content) => bff('/bff/account-lifecycle/deletion', 'PUT', { content }),
    restore: () => bff('/bff/account-lifecycle/deletion', 'DELETE'),
  }
}

// «Отписаться от треда» (E12-08, FR-NOTIFY, ADR-0214): the notifications of the comments under one post, turned off and on
// again from the menu of the post and of a notification. The calls need the person's access token, which only the site's
// server holds (ADR-0018), so the browser goes through /bff/muted-threads/{postId}.
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'

export interface MutedThreadsApi {
  /** Whether the person unsubscribed from the post's comments: 200 with `{ muted }`. */
  state(postId: string): Promise<RegistrationOutcome>
  mute(postId: string): Promise<RegistrationOutcome>
  unmute(postId: string): Promise<RegistrationOutcome>
}

const path = '/api/v1/notifications/me/muted-threads/{postId}'

/** The API calls with the person's token: the site's server makes them (server/routes/bff/muted-threads). */
export function ownMutedThreads(client: ApiClient): MutedThreadsApi {
  return {
    state: (postId) => outcome(() => client.GET(path, { params: { path: { postId } } })),
    mute: (postId) => outcome(() => client.PUT(path, { params: { path: { postId } } })),
    unmute: (postId) => outcome(() => client.DELETE(path, { params: { path: { postId } } })),
  }
}

async function bff(postId: string, method: 'GET' | 'PUT' | 'DELETE'): Promise<RegistrationOutcome> {
  try {
    const response = await $fetch.raw(`/bff/muted-threads/${encodeURIComponent(postId)}`, {
      method,
      ignoreResponseError: true,
    })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function mutedThreadsApi(): MutedThreadsApi {
  return {
    state: (postId) => bff(postId, 'GET'),
    mute: (postId) => bff(postId, 'PUT'),
    unmute: (postId) => bff(postId, 'DELETE'),
  }
}

/** Whether the thread is muted, by an answer of any of the calls; `null` when the call failed. */
export function mutedOf(result: RegistrationOutcome): boolean | null {
  const muted = (result.body as { muted?: unknown } | undefined)?.muted
  return result.status === 200 && typeof muted === 'boolean' ? muted : null
}

// The GIF picker's calls (E06-11, ADR-0162), through the site's server (server/routes/bff/gif-*.ts), which asks the
// API with the person's access token. The search is on only when the API says so: without the provider's key the
// «GIF» button is not shown. A failed call is an outcome, never a thrown error.
import type { GifKeep, GifPage, GifPick } from '../api/gifs'

/** What the picker and the comment form need; a test gives its own. */
export interface GifOperations {
  /** Whether the search is on. */
  status: () => Promise<boolean>
  /** A page of the search; an empty query gives the trending GIFs. */
  search: (q: string, cursor: string | null) => Promise<GifPage>
  favourites: () => Promise<GifPage>
  keep: (ref: string) => Promise<GifKeep>
  drop: (gifId: string) => Promise<GifKeep>
  /** Copies the GIF into the storage as the person's own picture. */
  pick: (ref: string) => Promise<GifPick>
}

let status: Promise<boolean> | null = null

async function call<T>(request: () => Promise<T>, failed: T): Promise<T> {
  try {
    return await request()
  } catch {
    return failed
  }
}

/** The calls through the site's server; the status is asked once per page load. */
export const bffGifs: GifOperations = {
  status: () =>
    (status ??= call(
      async () => (await $fetch<{ enabled: boolean }>('/bff/gif-status')).enabled === true,
      false,
    )),
  search: (q, cursor) =>
    call(() => $fetch<GifPage>('/bff/gifs', { query: cursor ? { q, cursor } : { q } }), { status: 'error' }),
  favourites: () => call(() => $fetch<GifPage>('/bff/gif-favourites'), { status: 'error' }),
  keep: (ref) =>
    call(() => $fetch<GifKeep>('/bff/gif-favourite', { method: 'PUT', body: { ref } }), { status: 'error' }),
  drop: (gifId) =>
    call(() => $fetch<GifKeep>('/bff/gif-favourite', { method: 'DELETE', query: { id: gifId } }), {
      status: 'error',
    }),
  pick: (ref) =>
    call(() => $fetch<GifPick>('/bff/gif-pick', { method: 'POST', body: { ref } }), { status: 'error' }),
}

// The GIF search and favourites (E06-11, ADR-0162). The site's server asks the API with the person's access token
// (server/routes/bff/gif-*.ts); the browser sees a GIF only through its signed reference: the preview comes from the
// API (gifPreviewPath), never from the provider, and a picked GIF is copied into the storage as the person's upload.
import type { ApiClient, components } from './client'

export type GifView = components['schemas']['GifView']

/** A page of GIFs from the search or the favourites, or why there is none. */
export type GifPage =
  | { status: 'found'; items: GifView[]; next: string | null }
  | { status: 'off' | 'unauthorized' | 'invalid' | 'error' }

/** What picking a GIF gave: the uploaded picture, or why there is none. */
export type GifPick =
  | { status: 'picked'; media: string }
  | { status: 'off' | 'unauthorized' | 'invalid' | 'too-large' | 'unsupported' | 'error' }

/** What keeping or removing a favourite gave. */
export type GifKeep = { status: 'done' | 'full' | 'off' | 'unauthorized' | 'invalid' | 'error' }

/** The preview of a GIF: GET /api/v1/gifs/preview?ref=, public, the reference is the permission (ADR-0162). */
export function gifPreviewPath(ref: string): string {
  return `/api/v1/gifs/preview?ref=${encodeURIComponent(ref)}`
}

/** Whether the search is on; off when the API cannot be reached, so the «GIF» button is never shown by mistake. */
export async function loadGifStatus(client: ApiClient): Promise<boolean> {
  try {
    const { data } = await client.GET('/api/v1/gifs/status')
    return data?.enabled === true
  } catch {
    return false
  }
}

function failure(status: number): 'off' | 'unauthorized' | 'invalid' | 'error' {
  if (status === 401) return 'unauthorized'
  if (status === 404) return 'off'
  if (status === 400) return 'invalid'
  return 'error'
}

/** A page of the search; without a query, the trending GIFs. */
export async function searchGifs(client: ApiClient, q: string, cursor: string | null): Promise<GifPage> {
  try {
    const query: { q?: string; cursor?: string } = {}
    if (q.trim() !== '') query.q = q.trim()
    if (cursor) query.cursor = cursor
    const { data, response } = await client.GET('/api/v1/gifs/search', { params: { query } })
    return data
      ? { status: 'found', items: data.items, next: data.next ?? null }
      : { status: failure(response.status) }
  } catch {
    return { status: 'error' }
  }
}

/** The person's favourite GIFs, the newest first. */
export async function loadGifFavourites(client: ApiClient): Promise<GifPage> {
  try {
    const { data, response } = await client.GET('/api/v1/gifs/favourites')
    return data ? { status: 'found', items: data.items, next: null } : { status: failure(response.status) }
  } catch {
    return { status: 'error' }
  }
}

/** Copies the GIF into the storage as the person's own picture. */
export async function pickGif(client: ApiClient, ref: string): Promise<GifPick> {
  try {
    const { data, response } = await client.POST('/api/v1/gifs/pick', { body: { ref } })
    if (data) return { status: 'picked', media: data.id }
    if (response.status === 413) return { status: 'too-large' }
    if (response.status === 415) return { status: 'unsupported' }
    return { status: failure(response.status) }
  } catch {
    return { status: 'error' }
  }
}

/** Keeps the GIF among the favourites; `full` at the cap. */
export async function keepGif(client: ApiClient, ref: string): Promise<GifKeep> {
  try {
    const { response } = await client.PUT('/api/v1/gifs/favourites', { body: { ref } })
    if (response.ok) return { status: 'done' }
    if (response.status === 409) return { status: 'full' }
    return { status: failure(response.status) }
  } catch {
    return { status: 'error' }
  }
}

/** Removes the GIF from the favourites. */
export async function dropGif(client: ApiClient, gifId: string): Promise<GifKeep> {
  try {
    const { response } = await client.DELETE('/api/v1/gifs/favourites/{gifId}', {
      params: { path: { gifId } },
    })
    return response.ok ? { status: 'done' } : { status: failure(response.status) }
  } catch {
    return { status: 'error' }
  }
}

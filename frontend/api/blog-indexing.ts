// Whether search engines may index the own blog (spec.md §6, ADR-0228). The calls need the person's access token, which
// only the site's server holds (ADR-0018), so the browser goes through /bff/blog-indexing
// (server/routes/bff/blog-indexing.*.ts).
import type { ApiClient } from './client'

/** GET /profiles/me/indexing: whether the blog is closed to search engines; null without a session or on a failure. */
export async function ownNoIndex(client: ApiClient): Promise<boolean | null> {
  try {
    const { data } = await client.GET('/api/v1/profiles/me/indexing')
    return data?.noIndex ?? null
  } catch {
    return null
  }
}

/** PUT /profiles/me/indexing: the saved choice, or null when it was not saved. */
export async function saveOwnNoIndex(client: ApiClient, noIndex: boolean): Promise<boolean | null> {
  try {
    const { data } = await client.PUT('/api/v1/profiles/me/indexing', { body: { noIndex } })
    return data?.noIndex ?? null
  } catch {
    return null
  }
}

export interface BlogIndexingApi {
  load(): Promise<boolean | null>
  save(noIndex: boolean): Promise<boolean | null>
}

/** The browser's calls, through the site's server. */
export function blogIndexingApi(): BlogIndexingApi {
  const path = '/bff/blog-indexing'
  return {
    load: () =>
      $fetch<{ noIndex: boolean }>(path)
        .then((data) => data.noIndex)
        .catch(() => null),
    save: (noIndex) =>
      $fetch<{ noIndex: boolean }>(path, { method: 'PUT', body: { noIndex } })
        .then((data) => data.noIndex)
        .catch(() => null),
  }
}

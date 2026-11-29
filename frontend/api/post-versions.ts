// The history of versions of a post (E07-09, FR-POST, ADR-0156): only its author reads it. Publishing and every saved
// edit of the published post make a version; bringing one back is a new version. The calls need the author's access
// token, which only the site's server holds (ADR-0018), so the browser goes through /bff/post-versions
// (server/routes/bff/post-versions.get.ts, post-version-restore.post.ts).
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'
import type { components } from './schema'

export type VersionOutcome = RegistrationOutcome

/** GET /api/v1/posts/{id}/versions: the versions the post keeps, the newest first. */
export type PostVersionList = components['schemas']['PostVersionList']

/** One line of the history. */
export type PostVersionSummary = components['schemas']['PostVersionSummary']

/** One version with its content and the plain text of each block. */
export type PostVersion = components['schemas']['PostVersionView']

/** The plain text of one block of a version. */
export type VersionBlock = components['schemas']['BlockText']

export interface PostVersionsApi {
  list(postId: string): Promise<VersionOutcome>
  get(postId: string, number: number): Promise<VersionOutcome>
  /** Brings the version back over the revision the author saw; 200 with the post as it now is. */
  restore(postId: string, number: number, expectedRevision: number): Promise<VersionOutcome>
}

/** The API calls with the author's token: the site's server makes them. */
export function ownPostVersions(client: ApiClient): PostVersionsApi {
  return {
    list: (id) => outcome(() => client.GET('/api/v1/posts/{id}/versions', { params: { path: { id } } })),
    get: (id, number) =>
      outcome(() => client.GET('/api/v1/posts/{id}/versions/{number}', { params: { path: { id, number } } })),
    restore: (id, number, expectedRevision) =>
      outcome(() =>
        client.POST('/api/v1/posts/{id}/versions/{number}/restore', {
          params: { path: { id, number } },
          body: { expectedRevision },
        }),
      ),
  }
}

async function bff(path: string, method: 'GET' | 'POST', body?: object): Promise<VersionOutcome> {
  try {
    const response = await $fetch.raw(path, { method, body, ignoreResponseError: true })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function postVersionsApi(): PostVersionsApi {
  return {
    list: (id) => bff(`/bff/post-versions?id=${encodeURIComponent(id)}`, 'GET'),
    get: (id, number) => bff(`/bff/post-versions?id=${encodeURIComponent(id)}&number=${number}`, 'GET'),
    restore: (id, number, expectedRevision) =>
      bff('/bff/post-version-restore', 'POST', { id, number, expectedRevision }),
  }
}

/** Whether the post has a history its author may open: it was published once, and it is not a repost. */
export function hasHistory(post: { publishedAt?: string | null; repostOfPostId?: string | null }): boolean {
  return Boolean(post.publishedAt) && !post.repostOfPostId
}

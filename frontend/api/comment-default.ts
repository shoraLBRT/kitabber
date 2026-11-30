// «Кто может комментировать по умолчанию» of the own blog (E09-14, FR-PROFILE, ADR-0166): what a new post starts with in
// the editor; each post still chooses its own (ADR-0150). The calls need the person's access token, which only the
// site's server holds (ADR-0018), so the browser goes through /bff/comment-default (server/routes/bff/comment-default.*.ts).
import type { ApiClient } from './client'
import { commentPolicies, type CommentPolicy } from './posts'

/** The policy the server names, or `null` for a name the site does not know. */
export function knownCommentPolicy(value: unknown): CommentPolicy | null {
  return commentPolicies.find((policy) => policy === value) ?? null
}

/** GET /profiles/me/comments; null without a session or on a failure. */
export async function ownCommentDefault(client: ApiClient): Promise<CommentPolicy | null> {
  try {
    const { data } = await client.GET('/api/v1/profiles/me/comments')
    return knownCommentPolicy(data?.comments)
  } catch {
    return null
  }
}

/** PUT /profiles/me/comments: the saved default, or null when it was not saved. */
export async function saveOwnCommentDefault(
  client: ApiClient,
  comments: CommentPolicy,
): Promise<CommentPolicy | null> {
  try {
    const { data } = await client.PUT('/api/v1/profiles/me/comments', { body: { comments } })
    return knownCommentPolicy(data?.comments)
  } catch {
    return null
  }
}

export interface CommentDefaultApi {
  load(): Promise<CommentPolicy | null>
  save(comments: CommentPolicy): Promise<CommentPolicy | null>
}

/** The browser's calls, through the site's server. */
export function commentDefaultApi(): CommentDefaultApi {
  return {
    load: () =>
      $fetch<{ comments: string }>('/bff/comment-default')
        .then((data) => knownCommentPolicy(data.comments))
        .catch(() => null),
    save: (comments) =>
      $fetch<{ comments: string }>('/bff/comment-default', { method: 'PUT', body: { comments } })
        .then((data) => knownCommentPolicy(data.comments))
        .catch(() => null),
  }
}

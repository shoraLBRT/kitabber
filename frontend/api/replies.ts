// Reply posts (E07-10, FR-POST, ADR-0163): a post written in reply to another one. «Ответить постом» opens the editor
// at /write?reply=<id>; the new draft names the original once (replyToPostId of POST /api/v1/posts), and the reply's
// page and the editor show the original as the card of an embedded post (ADR-0160): deleted, taken off or hidden from
// the reader, it is a placeholder. The original's page lists its published replies, newest first, from
// GET /api/v1/posts/{id}/replies with their number.
import type { ApiClient, components } from './client'
import type { PostLookup } from './posts'

export type ReplyCard = components['schemas']['EmbeddedPostView']
export type RepliesPage = components['schemas']['PostRepliesPage']

/**
 * The post a reply answers and its card as the reader may see it now: a `null` card is a deleted post, a missing one
 * not known yet (the editor still looks it up, or the lookup failed).
 */
export interface ReplyTarget {
  id: string
  card?: ReplyCard | null
}

export type RepliesLookup = { status: 'found'; page: RepliesPage } | { status: 'error' }

export const repliesPageSize = 20

/** The editor's address of a new reply to `postId`. */
export const replyEditorPath = (postId: string) => `/write?reply=${encodeURIComponent(postId)}`

export async function loadReplies(
  client: ApiClient,
  postId: string,
  cursor: string | null,
): Promise<RepliesLookup> {
  try {
    const { data } = await client.GET('/api/v1/posts/{id}/replies', {
      params: { path: { id: postId }, query: { limit: repliesPageSize, ...(cursor ? { cursor } : {}) } },
    })
    return data ? { status: 'found', page: data } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** The replies of `next` after those already shown, each once. */
export function appendReplies(shown: readonly ReplyCard[], next: readonly ReplyCard[]): ReplyCard[] {
  const seen = new Set(shown.map((r) => r.id))
  return [...shown, ...next.filter((r) => !seen.has(r.id))]
}

/**
 * The card the editor shows of the post a new reply answers, from the post's lookup (/bff/post): a found post is
 * shown, one taken off is `unpublished`, one kept from the reader is `hidden`, a missing one has no card. `null` when
 * the lookup failed: the editor keeps the target and says nothing of it.
 */
export function replyCardOf(id: string, lookup: PostLookup): ReplyCard | null | undefined {
  switch (lookup.status) {
    case 'found': {
      const view = (profile: NonNullable<typeof lookup.author>) => ({
        id: profile.id,
        type: profile.type,
        name: profile.name ?? null,
        nickname: profile.nickname ?? null,
        avatarSources: profile.avatarSources ?? [],
        verified: profile.verified ?? false,
      })
      return {
        id,
        state: lookup.post.status === 'published' ? 'shown' : 'unpublished',
        title: lookup.post.title ?? null,
        slug: lookup.post.slug ?? null,
        blog: view(lookup.blog),
        author: lookup.author ? view(lookup.author) : null,
        image: null,
        excerpt: '',
        publishedAt: lookup.post.publishedAt ?? null,
        authorAccountId: lookup.post.authorAccountId,
      }
    }
    case 'gone':
      return { id, state: 'unpublished', excerpt: '' }
    case 'sign-in':
    case 'blocked':
      return { id, state: 'hidden', excerpt: '' }
    case 'not-found':
      return null
    default:
      return undefined
  }
}

// Publishing a post from the editor (E05-09, FR-EDITOR, ADR-0046): the draft is saved first (POST /posts, or PUT
// /posts/{id} when an earlier attempt already made it), then POST /posts/{id}/publish runs the server's checks, and
// the outcome carries the post's canonical address for the page to open. A draft kept from a failed attempt comes
// back in `draftId`, so trying again does not make a second draft. An autosaved draft (E05-22, ADR-0131) is saved
// naming its revision: a draft another tab changed since is not overwritten (`conflict`).
import { antispamRefusal } from './antispam'
import type { ApiClient } from './client'
import { postPath, type CommentPolicy, type Post } from './posts'
import type { PostDocument } from '../editor/document'

export interface PublishInput {
  /** The draft an earlier attempt saved; `null` for the first one. */
  draftId: string | null
  /** The revision of `draftId` the text was written from (ADR-0131); without it the draft is saved as it is. */
  revision?: number | null
  title: string | null
  /** A topic, or `null` for «Без темы»: the author's own blog. */
  blogId: string | null
  body: PostDocument
  /** The cover (E05-24, ADR-0150): an uploaded image of the author's, `null` for none. */
  cover?: string | null
  /** Who may comment (E05-24, ADR-0150); missing keeps the draft's choice. */
  comments?: CommentPolicy
  /** Whether search engines are asked not to index it (ADR-0228); missing keeps the choice. */
  noIndex?: boolean
  /** The post a new draft replies to (E07-10, ADR-0163); the server sets it once, when the draft is created. */
  replyToPostId?: string | null
}

export type PublishOutcome =
  | { status: 'published'; post: Post; path: string }
  | { status: 'invalid'; errors: Record<string, string>; draftId: string | null; revision?: number | null }
  | { status: 'email-not-confirmed'; draftId: string; revision?: number | null }
  /** The antispam turned the post down (ADR-0172): the server's neutral message; the draft is kept. */
  | { status: 'refused'; message: string; draftId: string; revision?: number | null }
  | { status: 'conflict'; draftId: string }
  | { status: 'unauthorized' }
  | { status: 'error'; draftId: string | null; revision?: number | null }

/** The first message of each field of a validation problem (ADR-0006: `errors` keyed by field). */
function fieldErrors(problem: unknown): Record<string, string> {
  const errors = (problem as { errors?: Record<string, string[]> } | undefined)?.errors ?? {}
  return Object.fromEntries(
    Object.entries(errors)
      .filter(([, messages]) => messages.length > 0)
      .map(([field, messages]) => [field, messages[0]!]),
  )
}

const codeOf = (problem: unknown) => (problem as { code?: string } | undefined)?.code

export async function publishPost(client: ApiClient, input: PublishInput): Promise<PublishOutcome> {
  let draftId = input.draftId
  let revision = input.revision ?? null
  try {
    const body = {
      title: input.title,
      blogId: input.blogId,
      body: input.body,
      cover: input.cover ?? null,
      comments: input.comments,
      noIndex: input.noIndex,
      ...(input.replyToPostId ? { replyToPostId: input.replyToPostId } : {}),
    }
    const saved = draftId
      ? await client.PUT('/api/v1/posts/{id}', {
          params: { path: { id: draftId } },
          body: { ...body, expectedRevision: revision },
        })
      : await client.POST('/api/v1/posts', { body })
    if (!saved.data) {
      if (saved.response.status === 401) return { status: 'unauthorized' }
      if (saved.response.status === 409 && draftId) return { status: 'conflict', draftId }
      if (saved.response.status === 400)
        return { status: 'invalid', errors: fieldErrors(saved.error), draftId, revision }
      return { status: 'error', draftId, revision }
    }
    draftId = saved.data.id
    revision = saved.data.revision

    const published = await client.POST('/api/v1/posts/{id}/publish', { params: { path: { id: draftId } } })
    if (!published.data) {
      const status = published.response.status
      if (status === 401) return { status: 'unauthorized' }
      if (status === 403 && codeOf(published.error) === 'email_not_confirmed')
        return { status: 'email-not-confirmed', draftId, revision }
      if (status === 400)
        return { status: 'invalid', errors: fieldErrors(published.error), draftId, revision }
      const spam = antispamRefusal(status, published.error)
      if (spam) return { status: 'refused', message: spam, draftId, revision }
      return { status: 'error', draftId, revision }
    }

    const post = published.data
    const { data: blog } = await client.GET('/api/v1/profiles/{id}', {
      params: { path: { id: post.blogId } },
    })
    // Without the blog the id alone still finds the post: the page leads on to its canonical address.
    return { status: 'published', post, path: blog ? postPath(blog, post) : `/u/${post.blogId}/${post.id}` }
  } catch {
    return { status: 'error', draftId, revision }
  }
}

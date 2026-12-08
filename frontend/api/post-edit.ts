// Editing a published post (E07-16, FR-POST, FR-EDITOR, ADR-0157): the author opens it in the editor at
// /write?post=<id>; nothing goes to the server while they type, and «Сохранить» sends one PUT /api/v1/posts/{id}
// naming the revision the text was written from. The server holds the edit to the checks of publishing and keeps it as
// a version (ADR-0156); a post that moved on since (another tab or device saved it) is refused with 409 and nothing is
// overwritten.
import { antispamRefusal } from './antispam'
import type { ApiClient } from './client'
import { editableOf, type Draft } from './drafts'
import { lookUpPost, postPath, type CommentPolicy } from './posts'
import type { PostDocument } from '../editor/document'

/** A published post opened for editing: what the editor shows, and the post's address. */
export interface EditablePost extends Draft {
  path: string
  /** The reader is the co-author (E07-13, ADR-0232): they edit the title and the text, the settings stay the author's. */
  coAuthored?: boolean
}

export type PostEditLookup =
  { status: 'found'; post: EditablePost } | { status: 'missing' } | { status: 'error' }

export interface PostEditInput {
  postId: string
  /** The revision of the post the text was written from (ADR-0131). */
  revision: number
  title: string | null
  /** The post's blog: an edit keeps the post where it is. */
  blogId: string
  body: PostDocument
  cover: string | null
  /** Who may comment (ADR-0150); missing keeps the post's choice. */
  comments?: CommentPolicy
  /** Whether search engines are asked not to index it (ADR-0228); missing keeps the choice. */
  noIndex?: boolean
}

export type PostEditOutcome =
  | { status: 'saved'; path: string }
  /** The post changed since the text was written from it, or is not published any more: nothing was saved. */
  | { status: 'conflict' }
  | { status: 'invalid'; errors: Record<string, string> }
  /** The antispam turned the text down (ADR-0172): the server's neutral message. */
  | { status: 'refused'; message: string }
  | { status: 'unauthorized' }
  | { status: 'error' }

/** The address of the editor of the published post `id`. */
export const postEditorPath = (id: string) => `/write?post=${encodeURIComponent(id)}`

/** The published post the reader wrote or is the co-author of, not a repost, for the editor; anything else is `missing`. */
export async function loadPostForEdit(
  client: ApiClient,
  id: string,
  reader: string | null,
): Promise<PostEditLookup> {
  const found = await lookUpPost(client, id, reader)
  if (found.status === 'error') return { status: 'error' }
  if (
    found.status !== 'found' ||
    !(found.own || found.coAuthored) ||
    found.post.status !== 'published' ||
    found.post.repostOfPostId
  )
    return { status: 'missing' }
  return { status: 'found', post: { ...editableOf(found.post), path: found.path, coAuthored: !found.own } }
}

/** The first message of each field of a validation problem (ADR-0006: `errors` keyed by field). */
function fieldErrors(problem: unknown): Record<string, string> {
  const errors = (problem as { errors?: Record<string, string[]> } | undefined)?.errors ?? {}
  return Object.fromEntries(
    Object.entries(errors)
      .filter(([, messages]) => messages.length > 0)
      .map(([field, messages]) => [field, messages[0]!]),
  )
}

export async function savePostEdit(client: ApiClient, input: PostEditInput): Promise<PostEditOutcome> {
  try {
    const saved = await client.PUT('/api/v1/posts/{id}', {
      params: { path: { id: input.postId } },
      body: {
        title: input.title,
        blogId: input.blogId,
        body: input.body,
        cover: input.cover,
        comments: input.comments,
        noIndex: input.noIndex,
        expectedRevision: input.revision,
      },
    })
    const post = saved.data
    if (!post) {
      const status = saved.response.status
      if (status === 401) return { status: 'unauthorized' }
      if (status === 409 || status === 404) return { status: 'conflict' }
      if (status === 400) return { status: 'invalid', errors: fieldErrors(saved.error) }
      const spam = antispamRefusal(status, saved.error)
      if (spam) return { status: 'refused', message: spam }
      return { status: 'error' }
    }
    // Taken off in another tab meanwhile, the post was saved as a draft: it stays one, the editor says so.
    if (post.status !== 'published') return { status: 'conflict' }
    const { data: blog } = await client.GET('/api/v1/profiles/{id}', {
      params: { path: { id: post.blogId } },
    })
    // Without the blog the id alone still finds the post: the page leads on to its canonical address.
    return { status: 'saved', path: blog ? postPath(blog, post) : `/u/${post.blogId}/${post.id}` }
  } catch {
    return { status: 'error' }
  }
}

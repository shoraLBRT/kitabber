// Drafts with autosave (E05-22, FR-EDITOR, ADR-0131): the editor saves what is written as a draft — POST /posts the
// first time, then PUT /posts/{id} naming the revision the text was written from. A draft that moved on since (another
// tab saved it, or published it) is refused with 409 and nothing is overwritten; the editor then keeps its text as a
// separate draft. Reading a draft back is GET /posts/{id}: only its author sees it.
import type { ApiClient, components } from './client'
import type { ReplyTarget } from './replies'
import { commentPolicyOf, type CommentPolicy, type Post, type PostCover } from './posts'
import { ownProfile } from './profiles'
import type { PostDocument } from '../editor/document'
import { withMentionLabels } from '../editor/mentions'

export interface DraftSaveInput {
  /** The server's draft; `null` makes a new one. */
  draftId: string | null
  /** The revision the text was written from; `null` for a new draft. */
  revision: number | null
  title: string | null
  /** A topic, the author's own blog, or `null`: «Без темы» for a new draft, where the draft is for an existing one. */
  blogId: string | null
  /** The draft leaves its topic for «Без темы»: it goes to the author's own blog. */
  toOwnBlog?: boolean
  body: PostDocument
  /** The cover, an uploaded image of the author's (E05-24, ADR-0150); `null` or missing for none. */
  cover?: string | null
  /** Who may comment (E05-24, ADR-0150); missing keeps the draft's choice. */
  comments?: CommentPolicy
  /** Whether search engines are asked not to index it (ADR-0228); missing keeps the choice. */
  noIndex?: boolean
  /** The post a new draft replies to (E07-10, ADR-0163); the server sets it once, when the draft is created. */
  replyToPostId?: string | null
}

export type DraftSaveOutcome =
  | { status: 'saved'; draftId: string; revision: number; blogId: string }
  /** The draft moved on since the text was written from it, or is no longer a draft to save (deleted, published). */
  | { status: 'conflict' }
  | { status: 'invalid' }
  | { status: 'unauthorized' }
  | { status: 'error' }

/** A draft read back for the editor. */
export interface Draft {
  id: string
  revision: number
  title: string | null
  blogId: string
  body: PostDocument
  /** The cover with its sources; `null` without one (E05-24, ADR-0150). */
  cover: PostCover | null
  comments: CommentPolicy
  /** The author asks search engines not to index the post (ADR-0228). */
  noIndex: boolean
  /** The post it replies to with its card as the author may see it now (E07-10, ADR-0163); `null` for none. */
  replyTo?: ReplyTarget | null
}

export type DraftLookup = { status: 'found'; draft: Draft } | { status: 'missing' } | { status: 'error' }

export async function saveDraft(client: ApiClient, input: DraftSaveInput): Promise<DraftSaveOutcome> {
  try {
    let blogId = input.blogId
    if (input.draftId && blogId === null && input.toOwnBlog) {
      const own = await ownProfile(client)
      if (!own) return { status: 'error' }
      blogId = own.id
    }
    const body = {
      title: input.title,
      blogId,
      body: input.body,
      cover: input.cover ?? null,
      comments: input.comments,
      noIndex: input.noIndex,
      ...(input.replyToPostId ? { replyToPostId: input.replyToPostId } : {}),
    }
    const saved = input.draftId
      ? await client.PUT('/api/v1/posts/{id}', {
          params: { path: { id: input.draftId } },
          body: { ...body, expectedRevision: input.revision },
        })
      : await client.POST('/api/v1/posts', { body })
    if (saved.data && saved.data.status === 'draft')
      return {
        status: 'saved',
        draftId: saved.data.id,
        revision: saved.data.revision,
        blogId: saved.data.blogId,
      }
    const status = saved.response.status
    if (status === 401) return { status: 'unauthorized' }
    // A published post is not the draft any more: its text is kept as a new draft too.
    if (status === 409 || status === 404 || saved.data) return { status: 'conflict' }
    if (status === 400) return { status: 'invalid' }
    return { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** What the editor opens of a post: a draft (ADR-0131), or a published post to edit (E07-16, ADR-0157). */
export function editableOf(data: Post): Draft {
  return {
    id: data.id,
    revision: data.revision,
    title: data.title ?? null,
    blogId: data.blogId,
    // The server keeps a mention's blog id alone (ADR-0148): the editor shows the blog's name now.
    body: withMentionLabels(data.body as unknown as PostDocument, data.mentions),
    cover: data.cover ?? null,
    comments: commentPolicyOf(data.comments),
    noIndex: data.noIndex ?? false,
    ...(data.replyToPostId
      ? { replyTo: { id: data.replyToPostId, card: data.embeddedPosts?.[data.replyToPostId] ?? null } }
      : {}),
  }
}

export async function loadDraft(client: ApiClient, id: string): Promise<DraftLookup> {
  try {
    const { data, response } = await client.GET('/api/v1/posts/{id}', { params: { path: { id } } })
    if (data)
      return data.status === 'draft' && !data.repostOfPostId
        ? { status: 'found', draft: editableOf(data) }
        : { status: 'missing' }
    return response.status === 404 || response.status === 403 ? { status: 'missing' } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

// The section «Черновики» (E04-11, FR-PROFILE, ADR-0132): GET /api/v1/posts/drafts — the signed-in author's own
// drafts, last edited first, page by page. Only the author's token sees them.

/** One draft of the section: its title, the start of its text and when it was last edited. */
export type DraftCard = components['schemas']['DraftView']

export type DraftListPage = components['schemas']['CursorPageOfDraftView']

export type DraftListLookup = { status: 'found'; page: DraftListPage } | { status: 'error' }

export const draftsPath = '/drafts'

/** The address of the editor of the draft `id`. */
export const draftEditorPath = (id: string) => `/write?draft=${encodeURIComponent(id)}`

/** One page of the person's own drafts after `cursor`. */
export async function loadOwnDrafts(client: ApiClient, cursor?: string | null): Promise<DraftListLookup> {
  try {
    const { data } = await client.GET('/api/v1/posts/drafts', {
      params: { query: cursor ? { cursor } : {} },
    })
    return data ? { status: 'found', page: data } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** The drafts of the next page after the shown ones, without any already shown. */
export function appendDraftCards(shown: DraftCard[], page: DraftListPage): DraftCard[] {
  const seen = new Set(shown.map((card) => card.id))
  return [...shown, ...page.items.filter((card) => !seen.has(card.id))]
}

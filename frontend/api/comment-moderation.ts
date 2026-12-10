// A moderator's sanctions of comments (E15-04b, FR-MOD, ADR-0225): the comment alone is deleted, or hidden with every
// reply under it, with a reason the author is told; either is undone from the list above the comments. A moderator of
// the platform does it everywhere, the owner and the moderators of a topic under its posts. The calls need the person's
// access token, so the browser goes through /bff/comment-sanctions.
import type { ApiClient, components } from './client'

export type CommentSanction = components['schemas']['CommentSanctionView']

/** Whether the reader moderates the comments of a post, and the sanctions on them they may lift. */
export type CommentSanctions = components['schemas']['PostCommentSanctionsView']

export const commentSanctionKinds = ['comment_deletion', 'comment_thread_hiding'] as const
export type CommentSanctionKind = (typeof commentSanctionKinds)[number]

/** A sanction, or a guest comment erased on its author's request (E19-18, ADR-0256): what a comment's menu passes on. */
export type CommentModerationKind = CommentSanctionKind | 'guest_erasure'

export const noCommentSanctions: CommentSanctions = { allowed: false, sanctions: [], erasesGuests: false }

/** The longest note of an erasure: where the request came from (as the API's journal note). */
export const erasureNoteMaxLength = 1000

/** What the browser asks the site's server for (server/routes/bff/comment-sanctions.post.ts). */
export type CommentModerationAction =
  | { action: 'put'; id: string; kind: CommentSanctionKind; reason: string; note: string | null }
  | { action: 'lift'; id: string; kind: CommentSanctionKind }
  | { action: 'erase'; id: string; note: string }

const uuid = /^[0-9a-fA-F-]{36}$/

/** Whether `value` is an action the site's server passes on; it takes nothing else. */
export function commentModerationActionOf(value: unknown): CommentModerationAction | null {
  if (!value || typeof value !== 'object') return null
  const body = value as Record<string, unknown>
  if (body.action === 'erase') {
    const note = typeof body.note === 'string' ? body.note.trim() : ''
    const fits = note !== '' && note.length <= erasureNoteMaxLength
    return typeof body.id === 'string' && uuid.test(body.id) && fits
      ? { action: 'erase', id: body.id, note }
      : null
  }
  const kind = commentSanctionKinds.find((item) => item === body.kind)
  if (typeof body.id !== 'string' || !uuid.test(body.id) || !kind) return null
  if (body.action === 'lift') return { action: 'lift', id: body.id, kind }
  if (body.action !== 'put' || typeof body.reason !== 'string' || body.reason === '') return null
  const note = typeof body.note === 'string' && body.note.trim() !== '' ? body.note.trim() : null
  return { action: 'put', id: body.id, kind, reason: body.reason, note }
}

/** Carries the action out with the person's token; the API's status: 201 or 204 when done. */
export async function moderateComment(client: ApiClient, input: CommentModerationAction): Promise<number> {
  const params = { path: { commentId: input.id } }
  if (input.action === 'erase') {
    const { response } = await client.POST('/api/v1/moderation/comments/{commentId}/guest-erasure', {
      params,
      body: { note: input.note },
    })
    return response.status
  }
  const deletion = '/api/v1/moderation/comments/{commentId}/sanctions/comment_deletion'
  const hiding = '/api/v1/moderation/comments/{commentId}/sanctions/comment_thread_hiding'
  if (input.action === 'put') {
    const options = { params, body: { reason: input.reason, note: input.note } }
    const { response } =
      input.kind === 'comment_deletion'
        ? await client.POST(deletion, options)
        : await client.POST(hiding, options)
    return response.status
  }
  const { response } =
    input.kind === 'comment_deletion'
      ? await client.DELETE(deletion, { params })
      : await client.DELETE(hiding, { params })
  return response.status
}

/** What the reader may do under the post; nothing when it could not be read. */
export async function loadCommentSanctions(client: ApiClient, postId: string): Promise<CommentSanctions> {
  const { data } = await client.GET('/api/v1/moderation/posts/{postId}/comment-sanctions', {
    params: { path: { postId } },
  })
  return data ?? noCommentSanctions
}

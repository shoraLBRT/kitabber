// The tools of a topic's moderators on a post of the topic (E11-09, FR-TOPIC, ADR-0186): its owner and the moderators
// it appointed pin the post at the top of the topic (PUT and DELETE /api/v1/moderation/posts/{id}/topic-pin) and
// remove it from the topic with a reason (POST and DELETE …/sanctions/topic_removal); the reasons are
// GET /api/v1/moderation/reasons. The server refuses them in any other topic; every action goes to the moderators'
// journal. The calls need the person's access token, so the browser goes through /bff/topic-moderation.
import type { ApiClient, components } from './client'

export type SanctionReason = components['schemas']['SanctionReason']

/** The most characters of the moderator's words to the author (ModerationDbContext.NoteMaxLength). */
export const noteMaxLength = 1000

/** The reason that needs the moderator's words. */
export const otherReason = 'other'

/** What the browser asks the site's server for (server/routes/bff/topic-moderation.post.ts). */
export type TopicModerationAction =
  | { action: 'pin' | 'unpin'; id: string }
  | { action: 'remove'; id: string; reason: string; note: string | null }

const uuid = /^[0-9a-fA-F-]{36}$/

/** Whether `value` is an action the site's server passes on; it takes nothing else. */
export function topicModerationActionOf(value: unknown): TopicModerationAction | null {
  if (!value || typeof value !== 'object') return null
  const body = value as Record<string, unknown>
  if (typeof body.id !== 'string' || !uuid.test(body.id)) return null
  if (body.action === 'pin' || body.action === 'unpin') return { action: body.action, id: body.id }
  if (body.action !== 'remove' || typeof body.reason !== 'string' || body.reason === '') return null
  const note = typeof body.note === 'string' && body.note.trim() !== '' ? body.note.trim() : null
  return { action: 'remove', id: body.id, reason: body.reason, note }
}

/** The problem of the removal's form before it is sent, as the API checks it; `null` when it is fine. */
export function removalProblem(reason: string, note: string): string | null {
  if (reason === '') return 'reason'
  if (note.trim().length > noteMaxLength) return 'note-long'
  if (reason === otherReason && note.trim() === '') return 'note-missing'
  return null
}

/** Carries the action out with the person's token; the API's status: 201 or 204 when done. */
export async function moderateTopicPost(client: ApiClient, input: TopicModerationAction): Promise<number> {
  const options = { params: { path: { postId: input.id } } }
  if (input.action === 'remove') {
    const { response } = await client.POST('/api/v1/moderation/posts/{postId}/sanctions/topic_removal', {
      ...options,
      body: { reason: input.reason, note: input.note },
    })
    return response.status
  }
  const { response } =
    input.action === 'pin'
      ? await client.PUT('/api/v1/moderation/posts/{postId}/topic-pin', options)
      : await client.DELETE('/api/v1/moderation/posts/{postId}/topic-pin', options)
  return response.status
}

/** The reasons a moderator gives; `null` when they could not be read. */
export async function loadSanctionReasons(client: ApiClient): Promise<SanctionReason[] | null> {
  const { data } = await client.GET('/api/v1/moderation/reasons')
  return data ?? null
}

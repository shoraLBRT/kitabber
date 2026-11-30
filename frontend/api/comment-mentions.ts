// What the comment form's suggestion offers after `@` (E09-11, ADR-0165, docs/ui/comments.md): the people of this
// discussion first — the post's author and the latest commenters (GET /posts/{id}/participants) — then personal blogs
// from the search of blogs (E14-03), each blog once, eight at most. The browser asks through the site's own server
// (/bff/post-participants, /bff/search-blogs).
import type { ApiClient } from './client'
import type { components } from './schema'
import { searchResultsApi } from './search'
import { suggestionLimit } from './editor-suggestions'
import { fieldLabel } from '../utils/comment-mentions'

export type Participant = components['schemas']['ParticipantView']

/** A personal blog the form offers to mention; `participant` — its owner is in this discussion. */
export interface MentionSuggestion {
  id: string
  /** `@` and the name, else the nickname, as the field shows it. */
  label: string
  nickname: string | null
  participant: boolean
}

/** The two sources; null when the answer did not come. */
export interface CommentMentionSource {
  participants(postId: string, q: string): Promise<MentionSuggestion[] | null>
  blogs(q: string): Promise<MentionSuggestion[] | null>
}

/** What /bff/post-participants answers. */
export type ParticipantsLookup = { status: 'found'; participants: Participant[] } | { status: 'error' }

/** The people of a post's discussion who answer `q`, from the API (the site's server asks). */
export async function loadParticipants(
  client: ApiClient,
  postId: string,
  q: string,
): Promise<Participant[] | null> {
  try {
    const { data } = await client.GET('/api/v1/posts/{postId}/participants', {
      params: { path: { postId }, query: { q, limit: suggestionLimit } },
    })
    return data ?? null
  } catch {
    return null
  }
}

/** The participants first, then the blogs found, each blog once; null when neither answered. */
export async function mentionSuggestions(
  source: CommentMentionSource,
  postId: string,
  q: string,
): Promise<MentionSuggestion[] | null> {
  const [participants, blogs] = await Promise.all([source.participants(postId, q), source.blogs(q)])
  if (participants === null && blogs === null) return null
  const seen = new Set<string>()
  const result: MentionSuggestion[] = []
  for (const item of [...(participants ?? []), ...(blogs ?? [])]) {
    if (seen.has(item.id)) continue
    seen.add(item.id)
    result.push(item)
  }
  return result.slice(0, suggestionLimit)
}

/** The calls as the browser makes them: through the site's own server. */
export const bffCommentMentions: CommentMentionSource = {
  async participants(postId, q) {
    const found = await $fetch<ParticipantsLookup>('/bff/post-participants', { query: { postId, q } }).catch(
      (): ParticipantsLookup => ({ status: 'error' }),
    )
    return found.status === 'found'
      ? found.participants.map((person) => ({
          id: person.blogId,
          label: fieldLabel({ name: person.name ?? null, nickname: person.nickname ?? null }),
          nickname: person.nickname ?? null,
          participant: true,
        }))
      : null
  },
  async blogs(q) {
    const found = await searchResultsApi().blogs(q, 'personal', 0)
    if (found.status !== 'found') return null
    return found.page.items.slice(0, suggestionLimit).map((blog) => ({
      id: blog.id,
      label: fieldLabel({ name: blog.name ?? null, nickname: blog.nickname ?? null }),
      nickname: blog.nickname ?? null,
      participant: false,
    }))
  },
}

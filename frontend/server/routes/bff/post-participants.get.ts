// The people of a post's discussion the comment form's suggestion offers after `@` (E09-11, ADR-0165): the post's
// author and the latest commenters, without the person and the people they blocked. Only a signed-in person writes a
// comment, so the request goes with their access token (ADR-0018) and counts into their rate limit. A failure is an
// answer of its own, not an error status: the form still offers the blogs found by the search.
import { loadParticipants, type ParticipantsLookup } from '~/api/comment-mentions'

export default defineEventHandler(async (event): Promise<ParticipantsLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { postId, q } = getQuery(event)
  if (typeof postId !== 'string' || typeof q !== 'string' || !event.context.auth) return { status: 'error' }
  const participants = await loadParticipants(ownApiClient(event), postId, q)
  return participants === null ? { status: 'error' } : { status: 'found', participants }
})

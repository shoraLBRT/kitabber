import type { H3Event } from 'h3'
import { pinComment } from '~/api/comments'

/**
 * Pins (`pinned`) the comment of the query's `id` or takes its pin off (E09-12, ADR-0167) with the person's access
 * token; the API's refusal comes back with its status.
 */
export async function pinCommentEvent(event: H3Event, pinned: boolean): Promise<null> {
  setResponseHeader(event, 'cache-control', 'no-store')
  const id = getQuery(event).id
  if (typeof id !== 'string' || id === '')
    throw createError({ statusCode: 400, message: 'The comment is missing' })
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Signed out' })
  const status = await pinComment(ownApiClient(event), id, pinned)
  if (status === 0 || status >= 300)
    throw createError({ statusCode: status || 502, message: 'The pin was not changed' })
  setResponseStatus(event, 204)
  return null
}

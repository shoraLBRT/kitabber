// A moderator's action on a comment (E15-04b, ADR-0225): delete it or hide its thread with a reason, or undo either. The
// server makes the call with the person's access token (it never leaves the server, ADR-0018); a refusal keeps the API's
// status, and 204 says it is done.
import { commentModerationActionOf, moderateComment } from '~/api/comment-moderation'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const input = commentModerationActionOf(await readBody(event))
  if (!input) throw createError({ statusCode: 400, message: 'The action is missing' })
  const status = await moderateComment(ownApiClient(event), input)
  if (status === 0 || status >= 300)
    throw createError({ statusCode: status || 502, message: 'The comment was not changed' })
  setResponseStatus(event, 204)
  return null
})

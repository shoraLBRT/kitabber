// Bringing the notifications of the comments of a post back (E12-08, ADR-0214): DELETE
// /api/v1/notifications/me/muted-threads/{postId} with the person's access token (ADR-0018), answered with the API's
// status and body. No session: 401.
import { ownMutedThreads } from '~/api/muted-threads'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownMutedThreads(ownApiClient(event)).unmute(getRouterParam(event, 'id') ?? '')
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

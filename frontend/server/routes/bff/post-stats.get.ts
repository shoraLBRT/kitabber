// The statistics of the author's post (E16-19, ADR-0251): GET /api/v1/posts/{id}/stats for a period, with the person's
// access token (it never leaves the server, ADR-0018), answered with the API's status and body. No session: 401.
// Never cached.
import { ownPostStats, statsPeriodOf } from '~/api/post-stats'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const query = getQuery(event)
  if (typeof query.id !== 'string' || !/^[0-9a-fA-F-]{36}$/.test(query.id))
    throw createError({ statusCode: 400, message: 'The post is missing' })
  const result = await ownPostStats(ownApiClient(event)).get(query.id, statsPeriodOf(query))
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

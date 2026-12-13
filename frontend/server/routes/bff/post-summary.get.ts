// The automatic summary of a post (E17-11, ADR-0271): the post page asks here with `?id=<post>`, and the server asks
// GET /api/v1/posts/{id}/summary with the person's access token when there is one (it never leaves the server,
// ADR-0018), so the author sees the state and the switch. An unavailable API is a 502: the block shows the error with
// «Повторить». Never cached: the author's switch hides the summary at once.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadPostSummary } from '~/api/post-summary'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const query = getQuery(event)
  if (typeof query.id !== 'string' || !/^[0-9a-fA-F-]{36}$/.test(query.id))
    throw createError({ statusCode: 400, message: 'The post is missing' })
  const accessToken = event.context.auth?.accessToken
  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: {
      ...forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      ...(accessToken ? { authorization: `Bearer ${accessToken}` } : {}),
    },
  })
  const summary = await loadPostSummary(client, query.id)
  if (!summary) throw createError({ statusCode: 502, message: 'The summary is unavailable' })
  return summary
})

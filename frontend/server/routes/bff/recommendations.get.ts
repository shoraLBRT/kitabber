// «Читайте также» under a post (E07-12, ADR-0211): the post page asks here with `?postId=<id>`, and the server asks the
// API with the person's access token when there is one (it never leaves the server, ADR-0018), so the posts they opened
// and what they hid are left out. The answer is one person's and is never cached. An unavailable API is a 502: the block
// shows the error with «Повторить».
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadRecommendations } from '~/api/recommendations'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { postId } = getQuery(event)
  if (typeof postId !== 'string' || !/^[0-9a-fA-F-]{36}$/.test(postId))
    throw createError({ statusCode: 400, message: 'A post id is required' })
  const accessToken = event.context.auth?.accessToken
  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: {
      ...forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      ...(accessToken ? { authorization: `Bearer ${accessToken}` } : {}),
    },
  })
  const found = await loadRecommendations(client, postId)
  if (!found) throw createError({ statusCode: 502, message: 'The recommendations are unavailable' })
  return found
})

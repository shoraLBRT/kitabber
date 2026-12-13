// The reading of a post aloud (E17-12, ADR-0272): the post page asks here with `?id=<post>`, and the server asks
// GET /api/v1/posts/{id}/audio with the person's access token when there is one (it never leaves the server,
// ADR-0018), so the author sees the state and the switch. An unavailable API is a 502: the block shows the error with
// «Повторить». Never cached: the author's switch hides the player at once.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadPostAudio } from '~/api/post-audio'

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
  const audio = await loadPostAudio(client, query.id)
  if (!audio) throw createError({ statusCode: 502, message: 'The reading is unavailable' })
  return audio
})

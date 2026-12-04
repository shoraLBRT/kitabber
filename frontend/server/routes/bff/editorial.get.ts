// The widget «Материалы редакции» (E08-11, ADR-0196): the main feeds ask here, and the server asks the API with the
// person's access token when there is one (it never leaves the server, ADR-0018), so the posts they hid and the authors
// they blocked are left out. An unavailable API is a 502: the widget is then not shown.
import { createApiClient } from '~/api/client'
import { loadEditorialFeed } from '~/api/editorial'
import { forwardedHeaders } from '~/api/forwarded'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const accessToken = event.context.auth?.accessToken
  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: {
      ...forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      ...(accessToken ? { authorization: `Bearer ${accessToken}` } : {}),
    },
  })
  const feed = await loadEditorialFeed(client)
  if (!feed) throw createError({ statusCode: 502, message: 'The editorial materials are unavailable' })
  return feed
})

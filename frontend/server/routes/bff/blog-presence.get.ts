// Whether others see the person online, for the blog settings (E04-09, ADR-0231): the server asks the API for
// /profiles/me/presence with the person's access token (ADR-0018). 502 when the API fails or there is no session.
import { ownShowOnline } from '~/api/blog-presence'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const showOnline = await ownShowOnline(ownApiClient(event))
  if (showOnline === null)
    throw createError({ statusCode: 502, message: 'The presence choice is unavailable' })
  return { showOnline }
})

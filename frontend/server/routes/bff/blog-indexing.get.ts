// Whether the own blog is closed to search engines, for the settings (ADR-0228): the server asks the API for
// /profiles/me/indexing with the person's access token (ADR-0018). 502 when the API fails or there is no session.
import { ownNoIndex } from '~/api/blog-indexing'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const noIndex = await ownNoIndex(ownApiClient(event))
  if (noIndex === null) throw createError({ statusCode: 502, message: 'The indexing choice is unavailable' })
  return { noIndex }
})

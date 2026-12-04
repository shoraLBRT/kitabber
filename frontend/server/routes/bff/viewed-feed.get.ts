// A page of «Просмотренные» (E08-10, ADR-0195) for the browser: the server asks GET /api/v1/feeds/viewed with the
// person's access token (it never leaves the server, ADR-0018) and passes the page on. The history is one person's, so
// the answer is never cached. A guest has no history.
import { loadViewedFeed, type FeedLookup } from '~/api/feeds'

export default defineEventHandler(async (event): Promise<FeedLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Sign in to read your history' })
  const cursor = getQuery(event).cursor
  return loadViewedFeed(ownApiClient(event), typeof cursor === 'string' && cursor !== '' ? cursor : null)
})

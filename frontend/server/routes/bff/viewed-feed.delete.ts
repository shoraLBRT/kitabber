// Clearing «Просмотренные» (E08-10, ADR-0195): the server sends DELETE /api/v1/feeds/viewed with the person's access
// token (ADR-0018) and answers 204 once the history is gone, or the API's status.
import { clearViewedFeed } from '~/api/feeds'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Sign in to clear your history' })
  const status = await clearViewedFeed(ownApiClient(event))
  if (status >= 200 && status < 300) return sendNoContent(event)
  throw createError({ statusCode: status === 0 ? 502 : status, message: 'The history was not cleared' })
})

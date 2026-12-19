// Saving the order of «Моя лента» (E08-04a, ADR-0089): the browser sends the choice here, the server sends it on to
// PUT /preferences/me/feeds/my with the person's access token (ADR-0018) and answers with the API's status (204 when it
// is saved).
import { saveOwnMyFeedSort } from '~/api/preferences'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const client = ownApiClient(event)
  const body = (await readBody<{ sort?: unknown }>(event)) ?? {}
  const status = await saveOwnMyFeedSort(client, typeof body.sort === 'string' ? body.sort : null)
  if (status >= 200 && status < 300) return sendNoContent(event)
  throw createError({ statusCode: status === 0 ? 502 : status, message: 'The order was not saved' })
})

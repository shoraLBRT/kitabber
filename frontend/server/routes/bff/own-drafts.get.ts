// The section «Черновики» (E04-11, ADR-0132): the page asks here with `?cursor=`, and the server asks the API with the
// person's access token (it never leaves the server, ADR-0018). Without one there is nothing to show: 401. An
// unavailable API is a 502: the section shows the error with «Повторить».
import { loadOwnDrafts } from '~/api/drafts'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Sign in to see the drafts' })
  const cursor = getQuery(event).cursor
  const found = await loadOwnDrafts(ownApiClient(event), typeof cursor === 'string' && cursor ? cursor : null)
  if (found.status !== 'found') throw createError({ statusCode: 502, message: 'The drafts are unavailable' })
  return found.page
})

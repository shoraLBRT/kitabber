// Showing or hiding the own «онлайн» (E04-09, ADR-0231): the browser sends the choice here, the server sends it on to
// PUT /profiles/me/presence with the person's access token (ADR-0018).
import { saveOwnShowOnline } from '~/api/blog-presence'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ showOnline?: unknown }>(event)) ?? {}
  if (typeof body.showOnline !== 'boolean')
    throw createError({ statusCode: 400, message: 'The presence choice is missing' })
  const showOnline = await saveOwnShowOnline(ownApiClient(event), body.showOnline)
  if (showOnline === null)
    throw createError({ statusCode: 502, message: 'The presence choice was not saved' })
  return { showOnline }
})

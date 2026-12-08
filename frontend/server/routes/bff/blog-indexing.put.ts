// Closing the own blog to search engines or opening it (ADR-0228): the browser sends the choice here, the server sends it
// on to PUT /profiles/me/indexing with the person's access token (ADR-0018).
import { saveOwnNoIndex } from '~/api/blog-indexing'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ noIndex?: unknown }>(event)) ?? {}
  if (typeof body.noIndex !== 'boolean')
    throw createError({ statusCode: 400, message: 'The indexing choice is missing' })
  const noIndex = await saveOwnNoIndex(ownApiClient(event), body.noIndex)
  if (noIndex === null) throw createError({ statusCode: 502, message: 'The indexing choice was not saved' })
  return { noIndex }
})

// A draft for the editor after the first render (E05-22, ADR-0131): /write?draft=<id> reads its text and revision here
// with the person's access token (ADR-0018). A guest, a missing draft or a published post is `missing`.
import { loadDraft } from '~/api/drafts'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const id = getQuery(event).id
  if (typeof id !== 'string' || id === '')
    throw createError({ statusCode: 400, message: 'The draft is missing' })
  if (!event.context.auth) return { status: 'missing' }
  return loadDraft(ownApiClient(event), id)
})

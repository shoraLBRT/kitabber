// A published post for the editor after the first render (E07-16, ADR-0157): /write?post=<id> reads its text and
// revision here with the person's access token (ADR-0018). A guest, someone else's post, a draft or a repost is
// `missing`.
import { loadPostForEdit } from '~/api/post-edit'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const id = getQuery(event).id
  if (typeof id !== 'string' || !/^[0-9a-fA-F-]{36}$/.test(id))
    throw createError({ statusCode: 400, message: 'The post is missing' })
  if (!event.context.auth) return { status: 'missing' }
  return loadPostForEdit(ownApiClient(event), id, event.context.auth.accountId)
})

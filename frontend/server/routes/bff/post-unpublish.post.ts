// Taking a post off from the «…» menu of its page (E07-08, ADR-0155): the browser asks here, and the server sends POST
// /api/v1/posts/{id}/unpublish with the person's access token (it never leaves the server, ADR-0018). The answer is the
// post as it now is, a draft with its address kept; a refusal keeps the API's status.
import { unpublishPost } from '~/api/posts'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  if (!/^[0-9a-fA-F-]{36}$/.test(id)) throw createError({ statusCode: 400, message: 'The post is missing' })
  const result = await unpublishPost(ownApiClient(event), id)
  if ('status' in result)
    throw createError({ statusCode: result.status, message: 'The post was not taken off' })
  return result.post
})

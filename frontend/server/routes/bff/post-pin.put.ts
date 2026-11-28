// Pinning a post at the top of its author's blog from the «…» menu of its page (E04-07, ADR-0126): the browser asks
// here with `pinned` true or false, and the server sends PUT or DELETE /api/v1/posts/{id}/pin with the person's access
// token (it never leaves the server, ADR-0018). The answer is the post as it now is; a refusal keeps the API's status.
import { pinPost } from '~/api/posts'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  if (!/^[0-9a-fA-F-]{36}$/.test(id) || typeof body.pinned !== 'boolean')
    throw createError({ statusCode: 400, message: 'The post or the pin is missing' })
  const result = await pinPost(ownApiClient(event), id, body.pinned)
  if ('status' in result) throw createError({ statusCode: result.status, message: 'The pin was not changed' })
  return result.post
})

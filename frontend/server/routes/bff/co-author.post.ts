// The co-author of a post (E07-13, ADR-0232): inviting, accepting and ending, with the person's access token (it never
// leaves the server, ADR-0018). The API decides who may do what; its status and body are kept for the dialog's words.
import { nicknameOf, ownCoAuthor } from '~/api/co-author'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  if (!/^[0-9a-fA-F-]{36}$/.test(id)) throw createError({ statusCode: 400, message: 'The post is missing' })
  const api = ownCoAuthor(ownApiClient(event))
  let result
  if (body.action === 'invite')
    result = await api.invite(id, nicknameOf(typeof body.nickname === 'string' ? body.nickname : ''))
  else if (body.action === 'accept') result = await api.accept(id)
  else if (body.action === 'remove') result = await api.remove(id)
  else throw createError({ statusCode: 400, message: 'The action is unknown' })
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

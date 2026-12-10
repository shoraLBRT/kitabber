// The channel's edit offered to the author of a post (E19-11b, ADR-0254): read with the person's access token (it never
// leaves the server, ADR-0018); the answer is the API's status and body. No session: 401; the API unreachable: 502.
import { ownTelegramEdits } from '~/api/telegram-edits'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const id = getRouterParam(event, 'id') ?? ''
  if (id === '') throw createError({ statusCode: 400, message: 'The post is missing' })
  const result = await ownTelegramEdits(ownApiClient(event)).load(id)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

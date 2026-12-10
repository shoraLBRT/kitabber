// The answer to the channel's edit offered to the author of a post (E19-11b, ADR-0254): { action: 'apply' | 'keep' }
// applies it as the post's new version or dismisses it with the person's access token (it never leaves the server,
// ADR-0018) and answers with the API's status and problem. Another action: 400; no session: 401; the API unreachable: 502.
import { editActions, ownTelegramEdits } from '~/api/telegram-edits'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const id = getRouterParam(event, 'id') ?? ''
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const action = editActions.find((a) => a === body.action)
  if (id === '' || !action) throw createError({ statusCode: 400, message: 'The action is missing' })
  const result = await ownTelegramEdits(ownApiClient(event)).answer(id, action)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.status === 204 ? null : (result.body ?? null)
})

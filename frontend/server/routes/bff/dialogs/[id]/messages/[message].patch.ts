// Changing the text of the person's own message (E13-05, ADR-0216): PATCH /api/v1/dialogs/{id}/messages/{message} with the
// person's access token (ADR-0018), answered with the API's status and body. The API checks who, when and what. No
// session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const text = typeof body.text === 'string' ? body.text : ''
  const result = await ownDialogs(ownApiClient(event)).edit(dialogIdOf(event), messageIdOf(event), text)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

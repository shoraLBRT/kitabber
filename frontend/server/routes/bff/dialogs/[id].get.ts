// A dialog for its screen (E13-03, ADR-0203): GET /api/v1/dialogs/{id} with the person's access token (ADR-0018),
// answered with the API's status and body. No session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownDialogs(ownApiClient(event)).dialog(dialogIdOf(event))
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

// Deleting the person's own message for both people (E13-05, ADR-0216): DELETE /api/v1/dialogs/{id}/messages/{message}
// with the person's access token (ADR-0018), answered with the API's status. No session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownDialogs(ownApiClient(event)).remove(dialogIdOf(event), messageIdOf(event))
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

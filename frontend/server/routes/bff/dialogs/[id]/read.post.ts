// Marking a dialog read (E13-03, ADR-0202, ADR-0203): POST /api/v1/dialogs/{id}/read with the person's access token
// (ADR-0018), answered with the API's status and the new unread numbers. No session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownDialogs(ownApiClient(event)).markRead(dialogIdOf(event))
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

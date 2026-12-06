// A page of a dialog's messages, newest first (E13-03, ADR-0203): GET /api/v1/dialogs/{id}/messages?cursor= with the
// person's access token (ADR-0018), answered with the API's status and body. No session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const cursor = getQuery(event).cursor
  const result = await ownDialogs(ownApiClient(event)).messages(
    dialogIdOf(event),
    typeof cursor === 'string' ? cursor : null,
  )
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

// A page of the list of dialogs (E13-02, ADR-0202): GET /api/v1/dialogs?cursor= with the person's access token
// (ADR-0018), answered with the API's status and body. No session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const cursor = getQuery(event).cursor
  const result = await ownDialogs(ownApiClient(event)).load(typeof cursor === 'string' ? cursor : null)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

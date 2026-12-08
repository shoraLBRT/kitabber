// A page of the list of dialogs (E13-02, ADR-0202): GET /api/v1/dialogs?q=&cursor= with the person's access
// token (ADR-0018), answered with the API's status and body. No session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const { cursor, q } = getQuery(event)
  const result = await ownDialogs(ownApiClient(event)).load(
    typeof cursor === 'string' ? cursor : null,
    typeof q === 'string' ? q : '',
  )
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

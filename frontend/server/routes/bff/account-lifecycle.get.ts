// The account's freezing and deletion for the settings (E03-11, ADR-0180): GET /api/v1/account/lifecycle with the
// person's access token (ADR-0018), answered with the API's status and body. No session: 401.
import { ownLifecycle } from '~/api/account-lifecycle'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownLifecycle(ownApiClient(event)).load()
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

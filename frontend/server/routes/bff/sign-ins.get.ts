// The account's sign-in journal for the settings (E17-06b, ADR-0266): GET /api/v1/account/sign-ins with the person's
// access token (ADR-0018), answered with the API's status and body. No session: 401.
import { ownSignIns } from '~/api/sessions'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownSignIns(ownApiClient(event)).load()
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

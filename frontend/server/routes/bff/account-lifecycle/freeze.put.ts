// «Заморозить аккаунт» in the settings (E03-11, ADR-0180): PUT /api/v1/account/lifecycle/freeze with the person's
// access token (ADR-0018). No session: 401.
import { ownLifecycle } from '~/api/account-lifecycle'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownLifecycle(ownApiClient(event)).freeze()
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

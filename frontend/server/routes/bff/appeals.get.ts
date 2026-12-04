// The author's sanctions and bans that hold, with their appeals (E15-21, ADR-0192): GET
// /api/v1/moderation/appeals/mine with the person's access token (ADR-0018), answered with the API's status and body.
// No session: 401.
import { ownAppeals } from '~/api/appeals'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownAppeals(ownApiClient(event)).load()
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

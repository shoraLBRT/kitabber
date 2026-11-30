// The bans of the signed-in person for the shell's banner (E15-05, ADR-0171): GET /api/v1/moderation/me/restrictions
// with the person's access token (ADR-0018), answered with the API's status and body. No session: 401.
import { ownRestrictions } from '~/api/restrictions'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await ownRestrictions(ownApiClient(event)).load()
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

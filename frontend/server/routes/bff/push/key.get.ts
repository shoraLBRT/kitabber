// The public VAPID key of browser push (E12-06, ADR-0200): GET /api/v1/notifications/push/key, answered with the API's
// status and body; 404 while push is off, and the site then offers no push.
import { ownPush } from '~/api/push'

export default defineEventHandler(async (event) => {
  const result = await ownPush(ownApiClient(event)).key()
  setResponseHeader(event, 'cache-control', result.status === 200 ? 'public, max-age=3600' : 'no-store')
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

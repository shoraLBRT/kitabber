// The notification settings of the signed-in person (E12-05, ADR-0212): GET /api/v1/notifications/me/settings with
// their access token (ADR-0018), answered with the API's status and body. No session: 401.
import { ownNotificationSettings } from '~/api/notification-settings'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const result = await ownNotificationSettings(ownApiClient(event)).load()
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

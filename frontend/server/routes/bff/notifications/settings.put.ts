// One checkbox of the notification settings (E12-05, ADR-0212): PUT /api/v1/notifications/me/settings with the person's
// access token (ADR-0018), answered with the API's status and body. No session: 401.
import { ownNotificationSettings } from '~/api/notification-settings'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event).catch(() => null)) ?? {}
  const result = await ownNotificationSettings(ownApiClient(event)).save({
    event: typeof body.event === 'string' ? body.event : null,
    channel: typeof body.channel === 'string' ? body.channel : null,
    enabled: typeof body.enabled === 'boolean' ? body.enabled : null,
  })
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

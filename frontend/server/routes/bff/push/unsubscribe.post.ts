// Removing this browser's push subscription (E12-06, ADR-0200): POST
// /api/v1/notifications/me/push-subscriptions/remove with the person's access token (ADR-0018), answered with the
// API's status and body. No session: 401.
import { ownPush } from '~/api/push'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = await readBody<{ endpoint?: unknown }>(event).catch(() => null)
  const result = await ownPush(ownApiClient(event)).unsubscribe(
    typeof body?.endpoint === 'string' ? body.endpoint : '',
  )
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

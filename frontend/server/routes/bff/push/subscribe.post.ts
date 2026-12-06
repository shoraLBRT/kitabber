// Saving this browser's push subscription for the signed-in person (E12-06, ADR-0200), after they pressed «Включить»:
// POST /api/v1/notifications/me/push-subscriptions with the person's access token (ADR-0018), answered with the API's
// status and body. No session: 401.
import { ownPush, type PushSubscriptionJson } from '~/api/push'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<PushSubscriptionJson>(event).catch(() => null)) ?? {}
  const keys = body.keys && typeof body.keys === 'object' ? body.keys : {}
  const result = await ownPush(ownApiClient(event)).subscribe({
    endpoint: typeof body.endpoint === 'string' ? body.endpoint : undefined,
    keys: {
      p256dh: typeof keys.p256dh === 'string' ? keys.p256dh : '',
      auth: typeof keys.auth === 'string' ? keys.auth : '',
    },
  })
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

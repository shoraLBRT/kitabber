// What a browser push shows (E12-06, ADR-0200): the service worker gets only the notification's id and asks here. The
// site reads the notification with the person's access token (GET /api/v1/notifications/me/{id}, ADR-0018) and answers
// with its title, text and address, built as the feed's row; signed out or another account's: the API's 401 or 404,
// and the worker shows «Новое уведомление» that opens the feed.
import { ownPush, pushView, type PushView } from '~/api/push'
import type { Notification } from '~/api/notifications'

export default defineEventHandler(async (event): Promise<PushView | null> => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const id = getRouterParam(event, 'id') ?? ''
  if (!/^[0-9a-f-]{36}$/i.test(id)) throw createError({ statusCode: 404, message: 'No such notification' })
  const result = await ownPush(ownApiClient(event)).notification(id)
  if (result.status !== 200) {
    setResponseStatus(event, result.status === 0 ? 502 : result.status)
    return null
  }
  return pushView(result.body as Notification)
})

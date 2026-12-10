// The announcements of the author's post in their Telegram channels (E19-19, ADR-0257): GET
// /api/v1/posts/{id}/telegram-announcement with the person's access token (it never leaves the server, ADR-0018),
// answered with the API's status and body. Never cached.
import { ownTelegramAnnouncement } from '~/api/telegram-announcement'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const query = getQuery(event)
  if (typeof query.id !== 'string' || !/^[0-9a-fA-F-]{36}$/.test(query.id))
    throw createError({ statusCode: 400, message: 'The post is missing' })
  const result = await ownTelegramAnnouncement(ownApiClient(event)).load(query.id)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

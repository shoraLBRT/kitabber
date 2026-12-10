// The author announces their post in their Telegram channels (E19-19, ADR-0257): POST
// /api/v1/posts/{id}/telegram-announcement with the person's access token (it never leaves the server, ADR-0018),
// answered with the API's status and body.
import { ownTelegramAnnouncement } from '~/api/telegram-announcement'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const id = typeof body.id === 'string' ? body.id : ''
  if (!/^[0-9a-fA-F-]{36}$/.test(id)) throw createError({ statusCode: 400, message: 'The post is missing' })
  const result = await ownTelegramAnnouncement(ownApiClient(event)).announce(id)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

// Saving the privacy of the own blog (E04-10, ADR-0128): the browser sends «Скрытый профиль» and «Показывать посты
// всем» here, the server sends them on to PUT /profiles/me/privacy with the person's access token (ADR-0018).
import { saveOwnPrivacy } from '~/api/privacy'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ hiddenProfile?: unknown; showPostsToEveryone?: unknown }>(event)) ?? {}
  if (typeof body.hiddenProfile !== 'boolean' || typeof body.showPostsToEveryone !== 'boolean')
    throw createError({ statusCode: 400, message: 'The privacy is missing' })
  const saved = await saveOwnPrivacy(ownApiClient(event), {
    hiddenProfile: body.hiddenProfile,
    showPostsToEveryone: body.showPostsToEveryone,
  })
  if (!saved) throw createError({ statusCode: 502, message: 'The privacy was not saved' })
  return saved
})

// The settings of the signed-in account (E04-08, ADR-0070) for the browser: the server asks the API for
// /preferences/me with the person's access token (ADR-0018). 401 without a session, 502 when the API fails.
// The theme, the reading font and size are remembered for the pages this server renders next (ADR-0210, ADR-0230).
import { ownPreferences } from '~/api/preferences'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const preferences = await ownPreferences(ownApiClient(event))
  if (!preferences) throw createError({ statusCode: 502, message: 'The settings are unavailable' })
  await rememberAppearance(
    useStorage(sessionStorageMount),
    event.context.auth!.accountId,
    preferences.general,
  )
  return preferences
})

// The privacy of the own blog for the settings (E04-10, ADR-0128): the server asks the API for /profiles/me/privacy
// with the person's access token (ADR-0018). 502 when the API fails or there is no session.
import { ownPrivacy } from '~/api/privacy'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const privacy = await ownPrivacy(ownApiClient(event))
  if (!privacy) throw createError({ statusCode: 502, message: 'The privacy is unavailable' })
  return privacy
})

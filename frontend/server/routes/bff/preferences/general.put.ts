// Saving «Основные» of the signed-in account's settings (E04-08, ADR-0070; E02-09, ADR-0230): the browser sends what
// changed — the theme, the reading font or the text size — here, the server sends it on to PUT /preferences/me/general
// with the person's access token (ADR-0018) and answers with the API's status (204 when it is saved). What is left out
// stays as it was saved.
// A saved choice is remembered for the pages this server renders next (ADR-0210).
import { saveOwnGeneral } from '~/api/preferences'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const client = ownApiClient(event)
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const given = (value: unknown) => (typeof value === 'string' ? value : undefined)
  const change = {
    theme: given(body.theme),
    readingFont: given(body.readingFont),
    readingSize: given(body.readingSize),
  }
  const status = await saveOwnGeneral(client, change)
  if (status >= 200 && status < 300) {
    await rememberAppearance(useStorage(sessionStorageMount), event.context.auth!.accountId, change)
    return sendNoContent(event)
  }
  throw createError({ statusCode: status === 0 ? 502 : status, message: 'The settings were not saved' })
})

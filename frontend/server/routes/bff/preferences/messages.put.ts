// Saving «Личные сообщения» of the signed-in account's settings (E13-08, ADR-0204): the browser sends who may write to
// the person here, the server sends it on to PUT /preferences/me/messages with the person's access token (ADR-0018)
// and answers with the API's status (204 when it is saved).
import { saveOwnMessages } from '~/api/preferences'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<{ incoming?: unknown }>(event)) ?? {}
  const status = await saveOwnMessages(
    ownApiClient(event),
    typeof body.incoming === 'string' ? body.incoming : null,
  )
  if (status >= 200 && status < 300) return sendNoContent(event)
  throw createError({ statusCode: status === 0 ? 502 : status, message: 'The settings were not saved' })
})

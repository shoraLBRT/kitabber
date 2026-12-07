// Sending a message to a dialog (E13-03, ADR-0203): POST /api/v1/dialogs/{id}/messages with the text, the uploaded
// pictures (E13-04, ADR-0215) and the page's key for the message, with the person's access token (ADR-0018), answered with the API's status and body: 201 a new
// message, 200 the one already kept with that key. The API checks the text and the pictures. No session: 401.
import { ownDialogs } from '~/api/messages'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/iu

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const text = typeof body.text === 'string' ? body.text : ''
  const clientId = typeof body.clientId === 'string' && uuid.test(body.clientId) ? body.clientId : null
  const images = Array.isArray(body.images) ? body.images.map(String) : []
  if (images.some((image) => !uuid.test(image)))
    throw createError({ statusCode: 400, message: 'Not a picture' })
  const result = await ownDialogs(ownApiClient(event)).send(dialogIdOf(event), text, clientId, images)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

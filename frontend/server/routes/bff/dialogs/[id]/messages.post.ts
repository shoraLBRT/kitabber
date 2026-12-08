// Sending a message to a dialog (E13-03, ADR-0203): POST /api/v1/dialogs/{id}/messages with the text, the uploaded
// pictures (E13-04, ADR-0215) and the page's key for the message, with the person's access token (ADR-0018), answered with the API's status and body: 201 a new
// message, 200 the one already kept with that key. The API checks the text and the pictures. No session: 401.
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const { text, clientId, images } = await messageInputOf(event)
  const result = await ownDialogs(ownApiClient(event)).send(dialogIdOf(event), text, clientId, images)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

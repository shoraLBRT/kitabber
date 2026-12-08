// The first message to a person (#610, ADR-0219): POST /api/v1/dialogs/with/{accountId}/messages makes the dialog of the two
// or adds to the one they have. The body and the answers are those of a message to a dialog (../../[id]/messages.post.ts).
import { ownDialogs } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const { text, clientId, images } = await messageInputOf(event)
  const result = await ownDialogs(ownApiClient(event)).sendTo(dialogIdOf(event), text, clientId, images)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

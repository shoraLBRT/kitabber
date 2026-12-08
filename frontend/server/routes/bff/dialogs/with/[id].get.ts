// Where writing to a person begins (#610, ADR-0219): the owner of the blog the address names (a nickname or an id) and the
// dialog with them, if a message has made it, with the person's access token (ADR-0018). Only reads: it makes no dialog.
// Nobody to write to: 404. No session: 401.
import { startDialog } from '~/api/messages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const result = await startDialog(ownApiClient(event), getRouterParam(event, 'id', { decode: true }) ?? '')
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.body ?? null
})

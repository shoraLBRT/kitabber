// The answer to a proposal of a channel's post (E19-10, ADR-0243): { action: 'publish' | 'skip' } publishes the draft
// or deletes it with the person's access token (it never leaves the server, ADR-0018) and answers with the API's status
// and problem. Another action: 400; no session: 401; the API unreachable: 502.
import { ownTelegramProposals, proposalActions } from '~/api/telegram-proposals'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const id = getRouterParam(event, 'id') ?? ''
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const action = proposalActions.find((a) => a === body.action)
  if (id === '' || !action) throw createError({ statusCode: 400, message: 'The action is missing' })
  const result = await ownTelegramProposals(ownApiClient(event)).answer(id, action)
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return result.status === 204 ? null : (result.body ?? null)
})

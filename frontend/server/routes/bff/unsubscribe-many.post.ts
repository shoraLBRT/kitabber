// Unsubscribing from several blogs and topics at once from the section «Подписки» (E11-05, ADR-0130): the browser sends
// the ids here and the server sends them to the API with the person's access token (ADR-0018). The answer is the
// outcome (how many went, signed out, failed), not the API's.
import { bulkUnsubscribeMax, unsubscribeMany, type BulkUnsubscribeOutcome } from '~/api/own-subscriptions'

export default defineEventHandler(async (event): Promise<BulkUnsubscribeOutcome> => {
  setResponseHeader(event, 'cache-control', 'no-store')
  if (!event.context.auth) return { status: 'unauthorized' }
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const ids = Array.isArray(body.blogIds)
    ? body.blogIds.filter((id): id is string => typeof id === 'string')
    : []
  if (ids.length === 0 || ids.length > bulkUnsubscribeMax)
    throw createError({ statusCode: 400, message: `Send 1 to ${bulkUnsubscribeMax} blog ids` })
  return unsubscribeMany(ownApiClient(event), ids)
})

// The state of «Подписаться» on the cards of a feed and in a post's header (E11-03a, ADR-0227): GET
// /api/v1/subscriptions/marks with the person's access token, which stays on the server (ADR-0018). A guest has none.
import { loadSubscriptionMarks, maxSubscriptionMarks, type SubscriptionMarks } from '~/api/subscriptions'

export default defineEventHandler(async (event): Promise<SubscriptionMarks> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Signed out' })
  const query = getQuery(event)
  const ids = (Array.isArray(query.ids) ? query.ids : [query.ids]).filter(
    (id): id is string => typeof id === 'string' && id !== '',
  )
  if (ids.length === 0 || ids.length > maxSubscriptionMarks)
    throw createError({ statusCode: 400, message: 'The blogs are missing or too many' })
  const found = await loadSubscriptionMarks(ownApiClient(event), ids)
  if (!found) throw createError({ statusCode: 502, message: 'The subscriptions were not read' })
  return found
})

// The section «Подписки» (E11-05, ADR-0130): the page asks here with `?q=&type=&cursor=`, and the server asks the API
// with the person's access token (it never leaves the server, ADR-0018). Without one there is nothing to show: 401.
// An unavailable API is a 502: the section shows the error with «Повторить».
import { loadOwnSubscriptions, ownSubscriptionKinds, type OwnSubscriptionKind } from '~/api/own-subscriptions'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) throw createError({ statusCode: 401, message: 'Sign in to see the subscriptions' })
  const query = getQuery(event)
  const type = typeof query.type === 'string' && query.type ? query.type : 'all'
  if (!ownSubscriptionKinds.includes(type as OwnSubscriptionKind))
    throw createError({ statusCode: 400, message: 'The type is all, personal or topic' })
  const found = await loadOwnSubscriptions(
    ownApiClient(event),
    typeof query.q === 'string' ? query.q : '',
    type as OwnSubscriptionKind,
    typeof query.cursor === 'string' && query.cursor ? query.cursor : null,
  )
  if (found.status !== 'found')
    throw createError({ statusCode: 502, message: 'The subscriptions are unavailable' })
  return found.page
})

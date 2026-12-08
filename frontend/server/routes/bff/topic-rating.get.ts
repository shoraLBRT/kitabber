// A page of the topics of the section «Рейтинг» (E14-05, ADR-0220) for the browser. Each row says whether the reader
// follows that topic, so a signed-in person's request goes with their access token (it never leaves the server, ADR-0018)
// and the answer is never cached; a guest's goes without one.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { topicOrderOf } from '~/api/topic-rating'
import { loadTopicCatalog, type CatalogLookup } from '~/api/topics'

export default defineEventHandler(async (event): Promise<CatalogLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { order, cursor } = getQuery(event)
  const client = event.context.auth
    ? ownApiClient(event)
    : createApiClient({
        baseUrl: useRuntimeConfig().apiBase,
        headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      })
  return loadTopicCatalog(client, '', typeof cursor === 'string' ? cursor : undefined, topicOrderOf(order))
})

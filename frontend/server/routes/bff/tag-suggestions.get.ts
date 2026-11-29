// The tags the editor's suggestion offers after `#` (E05-21, ADR-0148): the tags of published posts that begin with
// the query, the most used first. They are the same for everyone, so the request goes without a token. A failure is
// an answer of its own, not an error status: the page shows «Не удалось загрузить подсказки».
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadTagSuggestions, type TagsLookup } from '~/api/editor-suggestions'

export default defineEventHandler(async (event): Promise<TagsLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { q } = getQuery(event)
  if (typeof q !== 'string' || q.trim() === '') return { status: 'error' }
  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
  })
  const tags = await loadTagSuggestions(client, q)
  return tags === null ? { status: 'error' } : { status: 'found', tags }
})

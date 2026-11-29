// The tags the editor's suggestion offers after `#` (E05-21, ADR-0148): the tags of recently published posts that
// begin with the query, the most used first. Only a signed-in author writes in the editor, so the request goes with
// the person's access token (ADR-0018) and counts into their rate limit. A failure is an answer of its own, not an
// error status: the page shows «Не удалось загрузить подсказки».
import { loadTagSuggestions, type TagsLookup } from '~/api/editor-suggestions'

export default defineEventHandler(async (event): Promise<TagsLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { q } = getQuery(event)
  if (typeof q !== 'string' || q.trim() === '' || !event.context.auth) return { status: 'error' }
  const tags = await loadTagSuggestions(ownApiClient(event), q)
  return tags === null ? { status: 'error' } : { status: 'found', tags }
})

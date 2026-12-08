// A page of the feed of a hashtag as this reader (ADR-0223).
import { parseTag } from '~/utils/hashtags'

export default defineEventHandler((event) => {
  const tag = parseTag(getRouterParam(event, 'tag', { decode: true }) ?? '')
  if (tag === null) throw createError({ statusCode: 404, message: 'Not a hashtag' })
  return readerRead(event, (api) =>
    api.GET('/api/v1/feeds/tags/{tag}', {
      params: { path: { tag }, query: readerCursorOf(event) },
      parseAs: 'text',
    }),
  )
})

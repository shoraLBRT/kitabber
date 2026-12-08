// The widget «Интересные блоги» as this reader (E14-07, ADR-0233, ADR-0223).
import { interestingBlogsShown } from '~/api/interesting-blogs'

export default defineEventHandler((event) =>
  readerRead(event, (api) =>
    api.GET('/api/v1/rating/blogs/interesting', {
      params: { query: { limit: interestingBlogsShown } },
      parseAs: 'text',
    }),
  ),
)

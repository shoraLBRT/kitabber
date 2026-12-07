// A page of the top of blogs (E14-04, ADR-0206) for the browser. Each row says whether the reader follows that blog and
// the reader's black list applies, so a signed-in person's request goes with their access token (it never leaves the
// server, ADR-0018) and the answer is never cached; a guest's goes without one.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadBlogRating, ratingPeriodOf, type RatingLookup } from '~/api/blog-rating'

export default defineEventHandler(async (event): Promise<RatingLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { period, cursor } = getQuery(event)
  const client = event.context.auth
    ? ownApiClient(event)
    : createApiClient({
        baseUrl: useRuntimeConfig().apiBase,
        headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      })
  return loadBlogRating(client, ratingPeriodOf(period), typeof cursor === 'string' ? cursor : undefined)
})

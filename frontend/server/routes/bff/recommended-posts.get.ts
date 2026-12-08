// The recommended posts of the section «Рейтинг» (E14-06, ADR-0221) for the browser: a signed-in person's request goes with
// their access token (it never leaves the server, ADR-0018), a guest's without one. The answer is one person's and is never
// cached.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadRecommendedPosts, type RecommendedPostsLookup } from '~/api/recommended-posts'

export default defineEventHandler(async (event): Promise<RecommendedPostsLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  return loadRecommendedPosts(
    event.context.auth
      ? ownApiClient(event)
      : createApiClient({
          baseUrl: useRuntimeConfig().apiBase,
          headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
        }),
  )
})

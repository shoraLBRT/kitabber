// The showcase of achievements of a personal blog (E16-14, ADR-0260) for the browser. A hidden profile shows it only to
// the signed-in, so a signed-in person's request goes with their access token (it never leaves the server, ADR-0018) and
// the answer is never cached; a guest's goes without one.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadBlogAchievements, type AchievementsLookup } from '~/api/achievements'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

export default defineEventHandler(async (event): Promise<AchievementsLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { blog } = getQuery(event)
  if (typeof blog !== 'string' || !uuid.test(blog)) return { status: 'error' }
  const client = event.context.auth
    ? ownApiClient(event)
    : createApiClient({
        baseUrl: useRuntimeConfig().apiBase,
        headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
      })
  return loadBlogAchievements(client, blog)
})

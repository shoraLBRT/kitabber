// The showcase of achievements of a personal blog (E16-14, ADR-0260) for the browser. It is the owner's personal section:
// the request goes with the signed-in person's access token (it never leaves the server, ADR-0018), the answer is never
// cached, and a guest is not asked for anything.
import { loadBlogAchievements, type AchievementsLookup } from '~/api/achievements'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

export default defineEventHandler(async (event): Promise<AchievementsLookup> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const { blog } = getQuery(event)
  if (typeof blog !== 'string' || !uuid.test(blog)) return { status: 'error' }
  if (!event.context.auth) return { status: 'error' }
  return loadBlogAchievements(ownApiClient(event), blog)
})

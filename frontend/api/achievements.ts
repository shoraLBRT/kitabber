// The showcase of achievements of a personal blog (E16-14, FR-PROFILE, ADR-0260): what its owner earned by their
// contribution — the first post, a series of posts, the first comment and the like. Nothing here is bought or given.
// A hidden profile shows it only to the signed-in, so the browser asks through the site's own server
// (/bff/blog-achievements), which adds the reader's token when there is one (ADR-0018).
import type { ApiClient } from './client'
import { outcome } from './registration'
import type { components } from './schema'

export type Achievement = components['schemas']['AchievementView']
export type AchievementsLookup =
  { status: 'found'; items: Achievement[] } | { status: 'hidden' } | { status: 'error' }
export type AchievementsState = AchievementsLookup | { status: 'loading' }

/** GET /achievements/blogs/{blogId}: the site's server asks with the reader's token, or without one for a guest. */
export async function loadBlogAchievements(client: ApiClient, blogId: string): Promise<AchievementsLookup> {
  const result = await outcome(() =>
    client.GET('/api/v1/achievements/blogs/{blogId}', { params: { path: { blogId } } }),
  )
  if (result.status === 200 && result.body)
    return { status: 'found', items: (result.body as { items: Achievement[] }).items }
  return result.status === 403 ? { status: 'hidden' } : { status: 'error' }
}

/** The call as the browser makes it: through the site's own server. */
export function fetchBlogAchievements(blogId: string): Promise<AchievementsLookup> {
  return $fetch<AchievementsLookup>('/bff/blog-achievements', { query: { blog: blogId } }).catch(
    (): AchievementsLookup => ({ status: 'error' }),
  )
}

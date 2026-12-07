// The top of blogs of the section «Рейтинг» (E14-04, FR-SEARCH, ADR-0206): the places the workers recalculate on a
// schedule, each with the place in the period before. Open to guests; the rows carry the reader's subscriptions and
// leave out the blogs they blocked, so the browser asks through the site's own server (/bff/blog-rating), which adds the
// reader's token when there is one (ADR-0018).
import type { ApiClient } from './client'
import { outcome } from './registration'
import type { components } from './schema'

export type RatedBlog = components['schemas']['RatedBlogView']
export type RatedBlogsPage = components['schemas']['CursorPageOfRatedBlogView']
export type RatingPeriod = 'month' | 'week'
export type RatingLookup = { status: 'found'; page: RatedBlogsPage } | { status: 'error' }

/** The periods in the order of the switch; the first one is the default and is not written into the address. */
export const ratingPeriods: readonly RatingPeriod[] = ['month', 'week']

/** The period an address carries; an unknown one is the default. */
export function ratingPeriodOf(value: unknown): RatingPeriod {
  return ratingPeriods.find((period) => period === value) ?? 'month'
}

/** The address of the rating of a period. */
export function ratingPath(period: RatingPeriod): string {
  return period === 'month' ? '/rating' : `/rating?period=${period}`
}

/** How a blog's place changed since the period before: risen or fallen by so many places, the same, or new. */
export type PlaceChange = { kind: 'up' | 'down'; by: number } | { kind: 'same' | 'new' }

export function placeChange(blog: Pick<RatedBlog, 'place' | 'previousPlace'>): PlaceChange {
  if (blog.previousPlace === null) return { kind: 'new' }
  const risen = blog.previousPlace - blog.place
  if (risen === 0) return { kind: 'same' }
  return risen > 0 ? { kind: 'up', by: risen } : { kind: 'down', by: -risen }
}

/** A page of the rating; the site's server asks with the reader's token, or without one for a guest. */
export async function loadBlogRating(
  client: ApiClient,
  period: RatingPeriod,
  cursor?: string,
): Promise<RatingLookup> {
  const result = await outcome(() =>
    client.GET('/api/v1/rating/blogs', { params: { query: { period, ...(cursor ? { cursor } : {}) } } }),
  )
  return result.status === 200 && result.body
    ? { status: 'found', page: result.body as RatedBlogsPage }
    : { status: 'error' }
}

/** The call as the browser makes it: through the site's own server. */
export function fetchBlogRating(period: RatingPeriod, cursor?: string): Promise<RatingLookup> {
  return $fetch<RatingLookup>('/bff/blog-rating', {
    query: { period, ...(cursor ? { cursor } : {}) },
  }).catch((): RatingLookup => ({ status: 'error' }))
}

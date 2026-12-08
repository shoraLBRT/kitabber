// The recommended posts of the section «Рейтинг» (E14-06, FR-SEARCH, ADR-0221), from GET /api/v1/recommendations: up to 20
// posts by the reader's subscriptions and the posts they opened, popular ones for a guest. The list is one person's, so the
// browser asks through the site's own server (/bff/recommended-posts), which adds their token when there is one (ADR-0018).
import type { ApiClient, components } from './client'

export type RecommendedPost = components['schemas']['RecommendedPostView']
export type RecommendedPosts = components['schemas']['RecommendedPostsView']
export type RecommendedPostsLookup = { status: 'found'; list: RecommendedPosts } | { status: 'error' }

export async function loadRecommendedPosts(client: ApiClient): Promise<RecommendedPostsLookup> {
  try {
    const { data } = await client.GET('/api/v1/recommendations')
    return data ? { status: 'found', list: data } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** The list as the browser reads it: through the site's own server. */
export function fetchRecommendedPosts(): Promise<RecommendedPostsLookup> {
  return $fetch<RecommendedPostsLookup>('/bff/recommended-posts').catch((): RecommendedPostsLookup => ({
    status: 'error',
  }))
}

/** The rows after «Подписаться» or its cancelling: every post of that blog or topic shows it. */
export function withBlogSubscription(
  items: readonly RecommendedPost[],
  blogId: string,
  subscribed: boolean,
): RecommendedPost[] {
  return items.map((item) => (item.post.blog?.id === blogId ? { ...item, subscribed } : item))
}

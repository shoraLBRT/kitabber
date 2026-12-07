// «Читайте также» under a post (E07-12, FR-POST, ADR-0211): 3 to 6 posts close to it by topic, tags and author, without
// those the reader opened and what they keep out of their feeds, from GET /api/v1/posts/{id}/recommendations. Each is
// the card of an embedded post (ADR-0160). An empty list means there is too little to recommend: no block is drawn.
import type { ApiClient, components } from './client'

export type RecommendationCard = components['schemas']['EmbeddedPostView']
export type Recommendations = components['schemas']['PostRecommendationsView']

/** The recommendations; `null` when the API cannot give them. */
export async function loadRecommendations(
  client: ApiClient,
  postId: string,
): Promise<Recommendations | null> {
  try {
    const { data } = await client.GET('/api/v1/posts/{id}/recommendations', {
      params: { path: { id: postId } },
    })
    return data ?? null
  } catch {
    return null
  }
}

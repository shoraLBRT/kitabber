// The widget «Интересные блоги» of the desktop's right column (E14-07, spec.md section 5, ADR-0233): the highest rated
// blogs of the month the reader is not subscribed to. The server leaves out the reader's own blog, the ones they follow
// and the black lists both ways, so a signed-in person is asked for through the site's server (useReaderApi).
import type { ApiClient, components } from './client'

export type InterestingBlog = components['schemas']['InterestingBlogView']

/** How many blogs the widget shows. */
export const interestingBlogsShown = 5

/** The widget's blogs, or `null` when they cannot be read. */
export async function loadInterestingBlogs(client: ApiClient): Promise<InterestingBlog[] | null> {
  try {
    const { data } = await client.GET('/api/v1/rating/blogs/interesting', {
      params: { query: { limit: interestingBlogsShown } },
    })
    return data?.blogs ?? null
  } catch {
    return null
  }
}

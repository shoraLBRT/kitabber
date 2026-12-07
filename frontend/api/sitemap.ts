// What the sitemap lists (E17-02, ADR-0208): the API gives the open posts, blogs and topics in parts, the site's server
// writes the addresses (server/routes/sitemap.xml.ts, server/routes/sitemap/[part].ts). `null` is a part that does not
// exist; a failure of the API is thrown, so a search engine gets an error to retry and never an empty list.
import type { ApiClient, components } from './client'

export type SitemapPart = components['schemas']['PostSitemapPart']
export type SitemapPost = components['schemas']['SitemapPostView']
export type SitemapBlog = components['schemas']['BlogAddress']

const failed = (what: string, status: number) => new Error(`The API did not give ${what}: ${status}`)

/** The parts of the sitemap: of the posts by month, and how many of the blogs. */
export async function sitemapParts(client: ApiClient): Promise<{ posts: SitemapPart[]; blogs: number }> {
  const [posts, blogs] = await Promise.all([
    client.GET('/api/v1/sitemap/posts'),
    client.GET('/api/v1/sitemap/blogs'),
  ])
  if (!posts.data) throw failed('the parts of posts', posts.response.status)
  if (!blogs.data) throw failed('the parts of blogs', blogs.response.status)
  return { posts: posts.data, blogs: blogs.data.parts }
}

export async function sitemapPosts(
  client: ApiClient,
  month: string,
  number: number,
): Promise<SitemapPost[] | null> {
  const { data, response } = await client.GET('/api/v1/sitemap/posts/{month}/{number}', {
    params: { path: { month, number } },
  })
  if (data) return data
  if (response.status === 404) return null
  throw failed('a part of posts', response.status)
}

export async function sitemapBlogs(client: ApiClient, number: number): Promise<SitemapBlog[] | null> {
  const { data, response } = await client.GET('/api/v1/sitemap/blogs/{number}', {
    params: { path: { number } },
  })
  if (data) return data
  if (response.status === 404) return null
  throw failed('a part of blogs', response.status)
}

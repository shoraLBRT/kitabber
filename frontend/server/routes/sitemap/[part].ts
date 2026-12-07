// A part of the sitemap (E17-02, ADR-0208): /sitemap/pages.xml, /sitemap/blogs-1.xml, /sitemap/posts-2026-11-1.xml.
import type { ApiClient } from '~/api/client'
import { sitemapBlogs, sitemapPosts } from '~/api/sitemap'
import { blogsSitemap, pagesSitemap, parsePartName, postsSitemap, type PartName } from '~/utils/sitemap'
import { guestApiClient, publicFile, siteOrigin, unavailable } from '../../utils/public-files'

async function write(client: ApiClient, part: PartName, origin: string): Promise<string | null> {
  if (part.kind === 'pages') return pagesSitemap(origin)
  if (part.kind === 'blogs') {
    const blogs = await sitemapBlogs(client, part.number)
    return blogs && blogsSitemap(blogs, origin)
  }
  const posts = await sitemapPosts(client, part.month, part.number)
  return posts && postsSitemap(posts, origin)
}

export default defineEventHandler(async (event) => {
  const part = parsePartName(getRouterParam(event, 'part') ?? '')
  const content =
    part &&
    (await write(guestApiClient(event), part, siteOrigin(event)).catch(() => {
      throw unavailable()
    }))
  if (!content) throw createError({ statusCode: 404, statusMessage: 'Not Found' })
  return publicFile(event, 'application/xml', 600, content)
})

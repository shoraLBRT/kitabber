// The files search engines start from (E17-02, spec.md §6, ADR-0208): robots.txt, the sitemap's index and its parts. Plain
// functions of what the API gave; the addresses are built by the same functions as the links of the pages, so the sitemap
// names the canonical address of a page and no other.
import { postPath, subsitePath } from '../api/posts'
import { topPeriodPath, topPeriods } from '../api/feeds'
import type { SitemapBlog, SitemapPart, SitemapPost } from '../api/sitemap'
import { escapeXml } from './xml'

/** The site's own pages in the sitemap; tests/seo/sitemap.spec.ts checks that they are open. */
export const sitemapPages = [
  '/',
  '/new',
  ...topPeriods.map(topPeriodPath),
  '/rating',
  '/rating/topics',
  '/topics',
  '/about',
  '/rules',
  '/recommendations',
  '/privacy',
]

/**
 * What crawlers do not fetch: the site's own endpoints, which are not pages. A page closed with `noindex`
 * (utils/indexing.ts) must not be here: a crawler that may not fetch a page never sees its mark.
 */
export const robotsDisallowed = ['/bff/', '/connect/', '/auth/sign-in', '/auth/callback']

export function robotsText(origin: string): string {
  return [
    'User-agent: *',
    ...robotsDisallowed.map((path) => `Disallow: ${path}`),
    '',
    `Sitemap: ${origin}/sitemap.xml`,
    '',
  ].join('\n')
}

/** A part of the sitemap by the name in its address (`/sitemap/<name>.xml`). */
export type PartName =
  { kind: 'pages' } | { kind: 'blogs'; number: number } | { kind: 'posts'; month: string; number: number }

/** The part a file name asks for; null for a name that is none. */
export function parsePartName(file: string): PartName | null {
  if (file === 'pages.xml') return { kind: 'pages' }
  const [, month, number] = file.match(/^(?:blogs|posts-(\d{4}-\d{2}))-([1-9]\d{0,5})\.xml$/) ?? []
  if (!number) return null
  return month ? { kind: 'posts', month, number: Number(number) } : { kind: 'blogs', number: Number(number) }
}

interface Entry {
  path: string
  modifiedAt?: string
}

const namespace = 'http://www.sitemaps.org/schemas/sitemap/0.9'

function file(root: string, item: string, entries: Entry[], origin: string): string {
  const lines = entries.map(({ path, modifiedAt }) => {
    const lastmod = modifiedAt ? `<lastmod>${new Date(modifiedAt).toISOString()}</lastmod>` : ''
    return `<${item}><loc>${escapeXml(origin + path)}</loc>${lastmod}</${item}>`
  })
  return [
    '<?xml version="1.0" encoding="UTF-8"?>',
    `<${root} xmlns="${namespace}">`,
    ...lines,
    `</${root}>`,
    '',
  ].join('\n')
}

/** `/sitemap.xml`: the index of the parts. */
export function sitemapIndex(parts: { posts: SitemapPart[]; blogs: number }, origin: string): string {
  return file(
    'sitemapindex',
    'sitemap',
    [
      { path: '/sitemap/pages.xml' },
      ...Array.from({ length: parts.blogs }, (_, index) => ({ path: `/sitemap/blogs-${index + 1}.xml` })),
      ...parts.posts.map(({ month, number, modifiedAt }) => ({
        path: `/sitemap/posts-${month}-${number}.xml`,
        modifiedAt,
      })),
    ],
    origin,
  )
}

export const pagesSitemap = (origin: string) =>
  file(
    'urlset',
    'url',
    sitemapPages.map((path) => ({ path })),
    origin,
  )

const address = (blog: SitemapBlog) => ({ ...blog, type: blog.type as 'personal' | 'topic' })

export const blogsSitemap = (blogs: SitemapBlog[], origin: string) =>
  file(
    'urlset',
    'url',
    blogs.map((blog) => ({ path: subsitePath(address(blog)) })),
    origin,
  )

export const postsSitemap = (posts: SitemapPost[], origin: string) =>
  file(
    'urlset',
    'url',
    posts.map((post) => ({ path: postPath(address(post.blog), post), modifiedAt: post.modifiedAt })),
    origin,
  )

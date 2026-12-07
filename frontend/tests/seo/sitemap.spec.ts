// Acceptance of E17-02 (#197, ADR-0208): robots.txt, the index of the sitemap's parts and the parts, with the canonical
// addresses of the pages. What the API lists is checked by its own tests (PostSitemapApiTests, BlogSitemapApiTests).
import { describe, expect, it, vi } from 'vitest'
import { createApiClient } from '../../api/client'
import { sitemapParts, sitemapPosts } from '../../api/sitemap'
import { canonicalOrigin, canonicalUrl } from '../../utils/share'
import { blogsSitemap, parsePartName, postsSitemap, robotsText, sitemapIndex } from '../../utils/sitemap'
import { escapeXml } from '../../utils/xml'

const origin = 'https://site.test'
const anna = { id: '0195f3a0-0000-7000-8000-0000000000b1', type: 'personal', nickname: 'anna' }
const unnamed = { id: '0195f3a0-0000-7000-8000-0000000000b3', type: 'personal', nickname: null }
const books = { id: '0195f3a0-0000-7000-8000-0000000000b4', type: 'topic', nickname: 'books' }

const locations = (xml: string) =>
  [...new DOMParser().parseFromString(xml, 'text/xml').querySelectorAll('loc')].map((loc) => loc.textContent)

describe('the sitemap', () => {
  it('lists its parts with the date of the last change', () => {
    const index = sitemapIndex(
      {
        blogs: 2,
        posts: [
          { month: '2026-10', number: 1, modifiedAt: '2026-11-02T08:00:00.1234567+00:00' },
          { month: '2026-11', number: 2, modifiedAt: '2026-11-20T10:00:00Z' },
        ],
      },
      origin,
    )
    expect(index).toMatch(/^<\?xml version="1\.0" encoding="UTF-8"\?>\n<sitemapindex xmlns="/)
    expect(locations(index)).toEqual([
      `${origin}/sitemap/pages.xml`,
      `${origin}/sitemap/blogs-1.xml`,
      `${origin}/sitemap/blogs-2.xml`,
      `${origin}/sitemap/posts-2026-10-1.xml`,
      `${origin}/sitemap/posts-2026-11-2.xml`,
    ])
    expect(index).toContain('<lastmod>2026-11-02T08:00:00.123Z</lastmod>')
    expect(index.match(/<lastmod>/g)).toHaveLength(2)
  })

  it('names the canonical address of every post, blog and topic', () => {
    expect(locations(blogsSitemap([anna, unnamed, books], origin))).toEqual([
      `${origin}/u/anna`,
      `${origin}/u/${unnamed.id}`,
      `${origin}/books`,
    ])
    const id = '0195f3a0-0000-7000-8000-0000000000c1'
    const modifiedAt = '2026-11-20T10:00:00Z'
    const posts = postsSitemap(
      [
        { id, slug: 'privet-mir', blog: anna, modifiedAt },
        { id, slug: null, blog: books, modifiedAt },
      ],
      origin,
    )
    expect(locations(posts)).toEqual([`${origin}/u/anna/${id}-privet-mir`, `${origin}/books/${id}`])
    expect(posts).toContain('<lastmod>2026-11-20T10:00:00.000Z</lastmod>')
  })

  it('reads the name of a part and refuses any other', () => {
    expect(parsePartName('pages.xml')).toEqual({ kind: 'pages' })
    expect(parsePartName('blogs-12.xml')).toEqual({ kind: 'blogs', number: 12 })
    expect(parsePartName('posts-2026-11-3.xml')).toEqual({ kind: 'posts', month: '2026-11', number: 3 })
    for (const name of [
      '',
      'pages',
      'blogs.xml',
      'blogs-0.xml',
      'posts-1.xml',
      'posts-2026-11.xml',
      'x-1.xml',
    ])
      expect(parsePartName(name), name).toBeNull()
  })

  it('tells a missing part from a failing API', async () => {
    const answer = vi.fn(() => Promise.resolve(Response.json({}, { status: 404 })))
    const client = createApiClient({ baseUrl: 'https://api.test', fetch: answer })
    expect(await sitemapPosts(client, '2026-11', 9)).toBeNull()
    answer.mockImplementation(() => Promise.resolve(Response.json({}, { status: 500 })))
    await expect(sitemapPosts(client, '2026-11', 1)).rejects.toThrow('500')
    await expect(sitemapParts(client)).rejects.toThrow('500')
  })
})

describe('robots.txt and the canonical address', () => {
  it('names the sitemap and closes only the endpoints', () => {
    expect(robotsText(origin)).toBe(
      [
        'User-agent: *',
        'Disallow: /bff/',
        'Disallow: /connect/',
        'Disallow: /auth/sign-in',
        'Disallow: /auth/callback',
        '',
        `Sitemap: ${origin}/sitemap.xml`,
        '',
      ].join('\n'),
    )
  })

  it('is one for every way to a page', () => {
    for (const path of ['/books', '/books/', '/books?from=feed', '/books/?a=1#comment'])
      expect(canonicalUrl(path, origin)).toBe(`${origin}/books`)
    expect(canonicalUrl('/?from=feed', origin)).toBe(`${origin}/`)
    expect(canonicalOrigin('https://site.test/', 'http://www.other.test')).toBe(origin)
    expect(canonicalOrigin('', 'http://localhost:3000')).toBe('http://localhost:3000')
  })
})

describe('text in XML', () => {
  it('is escaped, without the characters XML cannot hold', () => {
    expect(escapeXml(`<a href="x">Том & 'Джерри'</a>`)).toBe(
      '&lt;a href=&quot;x&quot;&gt;Том &amp; &#39;Джерри&#39;&lt;/a&gt;',
    )
    expect(escapeXml('а\u0000б\u000Bв\uD800г\uFFFFд\n🙂')).toBe('абвгд\n🙂')
  })
})

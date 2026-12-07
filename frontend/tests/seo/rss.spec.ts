// Acceptance of E17-02 (#197, ADR-0208): the RSS feed of a blog and of a topic. That a hidden blog has none, and that a
// guest's posts are asked for, is e2e/sitemap.spec.ts.
import { describe, expect, it } from 'vitest'
import type { FeedPost } from '../../api/feeds'
import type { Profile } from '../../api/profiles'
import { blogRss, rssItems, rssPath } from '../../utils/rss'

const origin = 'https://site.test'
const anna = {
  id: 'b1',
  type: 'personal',
  name: 'Анна & Ко',
  nickname: 'anna',
  description: 'О книгах <и> городах',
} as Profile
const books = { id: 'b4', type: 'topic', name: 'Книги', nickname: 'books', description: null } as Profile

const entry = (id: string, day: number, over: Record<string, unknown> = {}, around: Partial<FeedPost> = {}) =>
  ({
    post: {
      id,
      blogId: 'b1',
      title: `Пост ${id}`,
      slug: `post-${id}`,
      body: { version: 1, blocks: [{ id: 'p', type: 'paragraph', data: { text: `Текст ${id}` } }] },
      publishedAt: new Date(Date.UTC(2026, 10, day, 10)).toISOString(),
      mentions: {},
      ...over,
    },
    author: anna,
    topic: null,
    original: null,
    ...around,
  }) as unknown as FeedPost

const parse = (xml: string) => new DOMParser().parseFromString(xml, 'text/xml')
const texts = (xml: string, selector: string) =>
  [...parse(xml).querySelectorAll(selector)].map((element) => element.textContent)

describe('the RSS feed', () => {
  it('tells the blog and its posts', () => {
    const blocks = [
      { id: 'a', type: 'paragraph', data: { text: 'Если a &lt; b, то <b>да</b>' } },
      { id: 's', type: 'spoiler', data: { title: 'Финал', text: 'Убийца — дворецкий' } },
    ]
    const xml = blogRss(
      anna,
      [
        entry('c1', 20, {
          title: 'Том & <Джерри>',
          body: { version: 1, blocks },
          openGraphImage: 'https://img.test/a.jpg?x=1&y=2',
        }),
      ],
      origin,
    )
    expect(xml).toMatchInlineSnapshot(`
      "<?xml version="1.0" encoding="UTF-8"?>
      <rss version="2.0" xmlns:atom="http://www.w3.org/2005/Atom" xmlns:dc="http://purl.org/dc/elements/1.1/" xmlns:media="http://search.yahoo.com/mrss/">
      <channel>
      <title>Анна &amp; Ко</title>
      <link>https://site.test/u/anna</link>
      <description>О книгах &lt;и&gt; городах</description>
      <language>ru</language>
      <atom:link href="https://site.test/u/anna/rss.xml" rel="self" type="application/rss+xml"/>
      <item>
      <title>Том &amp; &lt;Джерри&gt;</title>
      <link>https://site.test/u/anna/c1-post-c1</link>
      <guid isPermaLink="false">c1</guid>
      <pubDate>Fri, 20 Nov 2026 10:00:00 GMT</pubDate>
      <dc:creator>Анна &amp; Ко</dc:creator>
      <description>Если a &amp;lt; b, то да</description>
      <media:content url="https://img.test/a.jpg?x=1&amp;y=2" medium="image"/>
      </item>
      </channel>
      </rss>
      "
    `)
    expect(xml).not.toContain('дворецкий')
  })

  it('has its own address for a blog and for a topic', () => {
    expect(rssPath(anna)).toBe('/u/anna/rss.xml')
    expect(rssPath(books)).toBe('/books/rss.xml')
    const xml = blogRss(books, [entry('c1', 20, {}, { topic: books as never })], origin)
    expect(xml).toContain(`<link>${origin}/books</link>`)
    expect(xml).toContain(`<link>${origin}/books/c1-post-c1</link>`)
    expect(xml).toContain('Посты и обсуждения темы «Книги»')
    expect(blogRss(books, [], origin)).not.toContain('<item>')
  })

  it('goes by date with the pinned post in its place, at most 20 posts', () => {
    const page = Array.from({ length: rssItems }, (_, index) => entry(`n${index}`, 28 - index))
    const guids = (posts: FeedPost[]) => texts(blogRss(anna, posts, origin), 'guid')
    expect(guids([entry('pinned', 1), ...page])).toEqual(page.map((item) => item.post.id))
    expect(guids([entry('pinned', 25), ...page.slice(0, 3)])).toEqual(['n0', 'n1', 'n2', 'pinned'])
  })

  it('names the original of a repost', () => {
    const original = { post: entry('c9', 1).post, author: anna, topic: null } as FeedPost['original']
    const repost = (repostText: string | null) =>
      blogRss(
        anna,
        [entry('r1', 20, { title: null, slug: null, body: { blocks: [] }, repostText }, { original })],
        origin,
      )
    expect(repost('Прочтите')).toContain('<title>Репост: Пост c9</title>')
    expect(repost('Прочтите')).toContain(`<link>${origin}/u/anna/r1</link>`)
    expect(repost('Прочтите')).toContain('<description>Прочтите</description>')
    expect(repost(null)).toContain('<description>Текст c9</description>')
  })
})

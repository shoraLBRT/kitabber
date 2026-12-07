// Acceptance of E17-01 (#196, ADR-0207): the title, the description, og:image and the JSON-LD of a post, and the markup of
// blogs and topics, as snapshots. That the server renders them, and that nothing closed leaks, is e2e/seo.spec.ts.
import { describe, expect, it } from 'vitest'
import brand from '../../../brand/brand.json'
import type { Post } from '../../api/posts'
import type { Profile } from '../../api/profiles'
import {
  blogMeta,
  cut,
  descriptionLength,
  isScholarly,
  postExcerpt,
  postMarkup,
  postMeta,
  postTitle,
} from '../../utils/seo'

const origin = 'https://site.test'
const boris = '0195f3a0-0000-7000-8000-0000000000b2'
const footnote = '0195f3a0-0000-7000-8000-0000000000f1'

const profile = (over: Partial<Profile> = {}) =>
  ({
    id: '0195f3a0-0000-7000-8000-0000000000b1',
    type: 'personal',
    name: 'Анна',
    nickname: 'anna',
    description: 'Пишу о книгах\nи городах.',
    hidden: false,
    openGraphImage: null,
    ...over,
  }) as Profile

const books = profile({ id: 'b4', type: 'topic', name: 'Книги', nickname: 'books', description: null })

const block = (type: string, data: Record<string, unknown>) => ({ id: type, type, data })
const paragraph = (text: string) => block('paragraph', { text })

const post = (blocks: unknown[], over: Partial<Post> = {}) =>
  ({
    id: '0195f3a0-0000-7000-8000-0000000000c1',
    title: 'Привет, мир',
    slug: 'privet-mir',
    body: { version: 1, blocks },
    status: 'published',
    updatedAt: '2026-11-21T10:00:00Z',
    publishedAt: '2026-11-20T10:00:00Z',
    editedAt: null,
    mentions: {},
    openGraphImage: null,
    ...over,
  }) as unknown as Post

const found = (value: Post, blog = profile(), author: Profile | null = profile()) => ({
  post: value,
  blog,
  author,
})

// The name of the product is written only in brand.json (ADR-0011), so the snapshots hold a placeholder.
const markup = (value: ReturnType<typeof found>) =>
  JSON.parse(postMarkup(value, origin).replaceAll(JSON.stringify(brand.name), '"<brand>"')) as object

const sourced = [
  paragraph(`Земля вращается<sup data-footnote="${footnote}"></sup>.`),
  block('footnotes', { items: [{ id: footnote, text: 'Коперник', url: 'https://example.test/c' }] }),
]

describe('the markup of a post', () => {
  it('is an Article with a description and the cover', () => {
    const value = found(
      post(
        [block('header', { text: 'Глава', level: 2 }), paragraph('Первый <b>абзац</b> поста &amp; ещё.')],
        {
          openGraphImage: 'https://img.test/cover.jpg',
          editedAt: '2026-11-21T10:00:00Z',
        },
      ),
    )
    expect(postMeta(value, origin)).toMatchInlineSnapshot(`
      {
        "articleAuthor": [
          "https://site.test/u/anna",
        ],
        "articleModifiedTime": "2026-11-21T10:00:00Z",
        "articlePublishedTime": "2026-11-20T10:00:00Z",
        "description": "Первый абзац поста & ещё.",
        "ogDescription": "Первый абзац поста & ещё.",
        "ogImage": "https://img.test/cover.jpg",
        "ogImageHeight": 630,
        "ogImageWidth": 1200,
        "ogTitle": "Привет, мир",
        "ogType": "article",
        "ogUrl": "https://site.test/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir",
        "title": "Привет, мир",
        "twitterCard": "summary_large_image",
      }
    `)
    expect(markup(value)).toMatchInlineSnapshot(`
      {
        "@context": "https://schema.org",
        "@type": "Article",
        "author": {
          "@type": "Person",
          "name": "Анна",
          "url": "https://site.test/u/anna",
        },
        "dateModified": "2026-11-21T10:00:00Z",
        "datePublished": "2026-11-20T10:00:00Z",
        "description": "Первый абзац поста & ещё.",
        "headline": "Привет, мир",
        "image": "https://img.test/cover.jpg",
        "mainEntityOfPage": "https://site.test/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir",
        "publisher": {
          "@type": "Organization",
          "logo": "https://site.test/share-image.png",
          "name": "<brand>",
          "url": "https://site.test/",
        },
        "url": "https://site.test/u/anna/0195f3a0-0000-7000-8000-0000000000c1-privet-mir",
      }
    `)
  })

  it('is a ScholarlyArticle for an article with sources; without pictures it has the brand’s one', () => {
    const value = found(post(sourced), books)
    expect(postMeta(value, origin)).toMatchInlineSnapshot(`
      {
        "articleAuthor": [
          "https://site.test/u/anna",
        ],
        "articleModifiedTime": undefined,
        "articlePublishedTime": "2026-11-20T10:00:00Z",
        "description": "Земля вращается.",
        "ogDescription": "Земля вращается.",
        "ogImage": "https://site.test/share-image.png",
        "ogImageHeight": 630,
        "ogImageWidth": 1200,
        "ogTitle": "Привет, мир",
        "ogType": "article",
        "ogUrl": "https://site.test/books/0195f3a0-0000-7000-8000-0000000000c1-privet-mir",
        "title": "Привет, мир",
        "twitterCard": "summary_large_image",
      }
    `)
    expect(markup(value)).toMatchInlineSnapshot(`
      {
        "@context": "https://schema.org",
        "@type": "ScholarlyArticle",
        "author": {
          "@type": "Person",
          "name": "Анна",
          "url": "https://site.test/u/anna",
        },
        "citation": [
          {
            "@type": "CreativeWork",
            "name": "Коперник",
            "url": "https://example.test/c",
          },
        ],
        "dateModified": "2026-11-20T10:00:00Z",
        "datePublished": "2026-11-20T10:00:00Z",
        "description": "Земля вращается.",
        "headline": "Привет, мир",
        "image": "https://site.test/share-image.png",
        "mainEntityOfPage": "https://site.test/books/0195f3a0-0000-7000-8000-0000000000c1-privet-mir",
        "publisher": {
          "@type": "Organization",
          "logo": "https://site.test/share-image.png",
          "name": "<brand>",
          "url": "https://site.test/",
        },
        "url": "https://site.test/books/0195f3a0-0000-7000-8000-0000000000c1-privet-mir",
      }
    `)
  })

  it('needs both a title and a source with an address to be scholarly', () => {
    expect(isScholarly(post(sourced))).toBe(true)
    expect(isScholarly(post(sourced, { title: null }))).toBe(false)
    const note = block('footnotes', { items: [{ id: footnote, text: 'Пояснение', url: '' }] })
    expect(isScholarly(post([sourced[0], note]))).toBe(false)
    expect(isScholarly(post([paragraph('Текст')]))).toBe(false)
  })

  it('has no author when the author’s blog cannot be read', () => {
    const value = found(post([paragraph('Текст')]), books, null)
    expect(postMeta(value, origin).articleAuthor).toBeUndefined()
    expect(markup(value)).not.toHaveProperty('author')
  })

  it('takes the title of a post without one from its text', () => {
    expect(postTitle(post([paragraph('Короткий пост.')], { title: null }))).toBe('Короткий пост.')
    expect(postTitle(post([], { title: null }))).toBe('Пост')
    expect(postMeta(found(post([], { title: null })), origin).description).toBe('Пост в блоге «Анна»')
  })

  it('writes mentions as names and never opens a spoiler', () => {
    const text = `Спасибо <a data-mention="${boris}"></a>!`
    const value = post([block('spoiler', { text: 'Убийца — садовник' }), paragraph(text)], {
      mentions: { [boris]: { id: boris, name: 'Борис', nickname: 'boris' } },
    })
    expect(postExcerpt(value, 200)).toBe('Спасибо @Борис!')
    expect(postExcerpt(post([block('spoiler', { text: 'Убийца — садовник' })]), 200)).toBe('')
  })

  it('reads lists, falls back to captions and takes the reposter’s words as plain text', () => {
    expect(postExcerpt(post([block('list', { items: ['раз', 'два'] })]), 200)).toBe('раз два')
    expect(postExcerpt(post([block('image', { media: 'm', caption: 'Закат' })]), 200)).toBe('Закат')
    expect(postExcerpt(post([], { repostText: 'Если a < b,\nто да' }), 200)).toBe('Если a < b, то да')
  })

  it('cuts a long text at a word, in characters people see', () => {
    expect(cut('раз два три', 11)).toBe('раз два три')
    expect(cut('раз два три', 10)).toBe('раз два…')
    expect(cut('раз два, три', 10)).toBe('раз два…')
    expect(cut('а'.repeat(20), 10)).toBe(`${'а'.repeat(9)}…`)
    expect(cut('👩‍👧'.repeat(5), 3)).toBe('👩‍👧👩‍👧…')
    const long = postMeta(found(post([paragraph('слово '.repeat(100))])), origin).description
    expect(long.length).toBeLessThanOrEqual(descriptionLength)
    expect(long).toMatch(/слово…$/)
  })
})

describe('the markup of blogs and topics', () => {
  it('describes a blog with its avatar', () => {
    expect(blogMeta(profile({ openGraphImage: 'https://img.test/a.jpg' }), origin)).toMatchInlineSnapshot(`
      {
        "description": "Пишу о книгах и городах.",
        "ogDescription": "Пишу о книгах и городах.",
        "ogImage": "https://img.test/a.jpg",
        "ogImageHeight": undefined,
        "ogImageWidth": undefined,
        "ogTitle": "Анна",
        "ogType": "profile",
        "ogUrl": "https://site.test/u/anna",
        "title": "Анна",
        "twitterCard": "summary",
      }
    `)
  })

  it('describes a topic without a description and an avatar', () => {
    expect(blogMeta(books, origin)).toMatchInlineSnapshot(`
      {
        "description": "Посты и обсуждения темы «Книги»",
        "ogDescription": "Посты и обсуждения темы «Книги»",
        "ogImage": "https://site.test/share-image.png",
        "ogImageHeight": 630,
        "ogImageWidth": 1200,
        "ogTitle": "Книги",
        "ogType": "website",
        "ogUrl": "https://site.test/books",
        "title": "Книги",
        "twitterCard": "summary_large_image",
      }
    `)
  })

  it('describes a blog without a description', () => {
    expect(blogMeta(profile({ description: ' ' }), origin).description).toBe(
      'Посты и комментарии блога «Анна»',
    )
  })
})

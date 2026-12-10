// Acceptance of E17-01 (#196, ADR-0207): closed pages are marked noindex. Every page of pages/ is in one of the two lists
// below, so a new page cannot be left open, or closed, by accident.
import { readdirSync } from 'node:fs'
import { join, relative } from 'node:path'
import { describe, expect, it } from 'vitest'
import { canonicalPath, isBlogClosed, isClosedPage, isPostClosed } from '../../utils/indexing'
import { robotsDisallowed, sitemapPages } from '../../utils/sitemap'

const pages = join(import.meta.dirname, '../../pages')
const post = '0195f3a0-0000-7000-8000-0000000000c1-privet'

const open: Record<string, string[]> = {
  'index.vue': ['/'],
  'popular.vue': ['/popular'],
  'new.vue': ['/new'],
  'top/[period].vue': ['/top/week'],
  'rating/index.vue': ['/rating'],
  'rating/topics.vue': ['/rating/topics'],
  'tags/[tag].vue': ['/tags/книги'],
  'topics/index.vue': ['/topics'],
  '[topic].vue': ['/books'],
  '[topic]/index.vue': ['/books', '/books/'],
  '[topic]/comments.vue': ['/books/comments'],
  'u/[blog].vue': ['/u/anna'],
  // A nickname may be the name of a closed section: only the section itself is closed.
  'u/[blog]/index.vue': ['/u/anna', '/u/login', '/u/settings'],
  'u/[blog]/comments.vue': ['/u/anna/comments'],
  'post.vue': [`/u/anna/${post}`, `/books/${post}`, `/comments/${post}`, `/u/comments/${post}`],
  'about.vue': ['/about'],
  'privacy.vue': ['/privacy'],
  'recommendations.vue': ['/recommendations'],
  'rules.vue': ['/rules'],
}

const closed: Record<string, string[]> = {
  'rating/posts.vue': ['/rating/posts'],
  'appeals.vue': ['/appeals'],
  'auth/telegram.vue': ['/auth/telegram'],
  'bookmarks.vue': ['/bookmarks'],
  'bookmarks/index.vue': ['/bookmarks', '/bookmarks/'],
  'bookmarks/comments.vue': ['/bookmarks/comments'],
  'branch.vue': [
    `/u/anna/${post}/comments/${post.slice(0, 36)}`,
    `/books/${post}/comments/${post.slice(0, 36)}`,
  ],
  'brand.vue': ['/brand'],
  'drafts.vue': ['/drafts'],
  'login.vue': ['/login', '/Login'],
  'menu.vue': ['/menu'],
  'messages/index.vue': ['/messages'],
  'messages/[id].vue': ['/messages/1'],
  'my.vue': ['/my'],
  'notifications.vue': ['/notifications'],
  'onboarding.vue': ['/onboarding'],
  'profile.vue': ['/profile'],
  'reactions.vue': ['/reactions'],
  'register.vue': ['/register'],
  'unsubscribe.vue': ['/unsubscribe'],
  'settings/account.vue': ['/settings/account'],
  'settings/blog.vue': ['/settings/blog'],
  'settings/cookies.vue': ['/settings/cookies'],
  'settings/feeds.vue': ['/settings/feeds'],
  'settings/general.vue': ['/settings/general'],
  'settings/index.vue': ['/settings'],
  'settings/notifications.vue': ['/settings/notifications'],
  'settings/privacy.vue': ['/settings/privacy'],
  'settings/telegram.vue': ['/settings/telegram'],
  'stats/[post].vue': ['/stats/0195f3a0-0000-7000-8000-0000000000c1'],
  'stats/blog/[blog].vue': ['/stats/blog/0195f3a0-0000-7000-8000-0000000000b1'],
  'subscriptions.vue': ['/subscriptions'],
  'tokens.vue': ['/tokens'],
  'topics/new.vue': ['/topics/new'],
  'topics/[id]/manage.vue': ['/topics/books/manage'],
  'ui.vue': ['/ui'],
  'viewed.vue': ['/viewed'],
  'write.vue': ['/write'],
  'write-preview.vue': ['/write/preview/1'],
}

describe('pages closed to search engines', () => {
  it('names every page of the site once', () => {
    const files = readdirSync(pages, { recursive: true, withFileTypes: true })
      .filter((entry) => entry.isFile() && entry.name.endsWith('.vue'))
      .map((entry) => relative(pages, join(entry.parentPath, entry.name)).replaceAll('\\', '/'))
    expect([...Object.keys(open), ...Object.keys(closed)].sort()).toEqual(files.sort())
  })

  it.each(Object.entries(open))('%s is open', (_, addresses) => {
    for (const address of addresses) expect(isClosedPage(address), address).toBe(false)
  })

  it.each(Object.entries(closed))('%s is closed', (_, addresses) => {
    for (const address of addresses) expect(isClosedPage(address), address).toBe(true)
  })

  // E17-02 (#197, ADR-0208).
  it('lists every open page of the site itself in the sitemap by its main address, and no closed one', () => {
    const own = Object.entries(open)
      .filter(([file]) => !file.includes('[') && file !== 'post.vue')
      .flatMap(([, addresses]) => addresses)
      .filter((address) => canonicalPath(address) === address)
    const listed = sitemapPages.filter((path) => !path.startsWith('/top/'))
    expect([...listed].sort()).toEqual(own.sort())
    expect(sitemapPages.filter((path) => isClosedPage(path))).toEqual([])
  })

  // E08-05a (#406, ADR-0222): the home page and /popular show the same feed.
  it('names the home page as the main address of «Популярное», and any other page as its own', () => {
    expect(['/popular', '/popular/', '/', '/new', '/top/week'].map(canonicalPath)).toEqual([
      '/',
      '/',
      '/',
      '/new',
      '/top/week',
    ])
  })

  it('lets crawlers fetch every page: a closed one is closed by its noindex, which they must see', () => {
    for (const address of [...Object.values(open), ...Object.values(closed)].flat())
      expect(
        robotsDisallowed.filter((path) => address.startsWith(path)),
        address,
      ).toEqual([])
  })

  it('closes the search results, not the rating', () => {
    expect(isClosedPage('/rating', { q: 'коты' })).toBe(true)
    expect(isClosedPage('/rating', { period: 'month' })).toBe(false)
    expect(isClosedPage('/rating/topics', { order: 'activity' })).toBe(false)
    expect(isClosedPage('/rating', { q: '' })).toBe(false)
  })

  // #586 (ADR-0228)
  it('closes what its author closed: a post alone, or a blog with the posts in it', () => {
    const openBlog = { hidden: false, noIndex: false }
    expect(isBlogClosed(openBlog)).toBe(false)
    expect(isBlogClosed({ hidden: false, noIndex: true })).toBe(true)
    expect(isBlogClosed({ hidden: true, noIndex: false })).toBe(true)
    expect(isPostClosed({ noIndex: false }, openBlog)).toBe(false)
    expect(isPostClosed({ noIndex: true }, openBlog)).toBe(true)
    expect(isPostClosed({ noIndex: false }, { noIndex: true })).toBe(true)
  })
})

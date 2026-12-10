// The pages closed to search engines (E17-01, spec.md §6, ADR-0207): app.vue gives them
// `<meta name="robots" content="noindex">`. Closed are the person's own sections, the sign-in flows, the editor, the
// search results, the screen of one comment branch and the design showcases. A page is open or closed by its address
// here, in one list; tests/seo/indexing.spec.ts knows every page of the site, so a new page has to be put on one side.
// What depends on the content closes itself: a hidden blog (pages/u/[blog].vue), a post guests cannot read
// (pages/post.vue), and what its author closed to search engines (ADR-0228, the functions at the end).
import type { Post } from '../api/posts'
import type { Profile } from '../api/profiles'

/** Sections closed with everything under them, by the first segment of the address. */
const closedSections = new Set([
  'appeals',
  'auth',
  'bookmarks',
  'brand',
  'drafts',
  'login',
  'menu',
  'messages',
  'my',
  'notifications',
  'onboarding',
  'profile',
  'reactions',
  'register',
  'settings',
  'stats',
  'subscriptions',
  'tokens',
  'ui',
  'unsubscribe',
  'viewed',
  'write',
])

const closedAddresses = [
  // The recommended posts are chosen for the reader (ADR-0221).
  /^\/rating\/posts$/,
  // Creating a topic and managing one.
  /^\/topics\/new$/,
  /^\/topics\/[^/]+\/manage$/,
  // One branch of the comments of a post (pages/branch.vue): the post's own address holds them all.
  /\/[0-9a-f]{8}-[^/]*\/comments\/[^/]+$/,
]

/** Open pages that show what another address shows: search engines are told of that other one (E08-05a, ADR-0222). */
const canonicalPaths: Record<string, string> = { '/popular': '/' }

/** The path `rel=canonical` names for a page: its own, unless the same page has a main address. */
export function canonicalPath(path: string): string {
  return canonicalPaths[path.replace(/\/+$/, '').toLowerCase()] ?? path
}

/** Whether the page at the address asks search engines not to index it. */
export function isClosedPage(path: string, query: Record<string, unknown> = {}): boolean {
  const address = (path.replace(/\/+$/, '') || '/').toLowerCase()
  if (closedSections.has(address.split('/')[1] ?? '')) return true
  if (closedAddresses.some((pattern) => pattern.test(address))) return true
  // The search results live at the rating's address with a query (ADR-0124).
  return address === '/rating' && Boolean(query.q)
}

/** Whether a blog's page is closed to search engines: the profile is hidden (ADR-0128) or its owner chose so (ADR-0228). */
export function isBlogClosed(blog: Pick<Profile, 'hidden' | 'noIndex'>): boolean {
  return Boolean(blog.hidden || blog.noIndex)
}

/**
 * Whether the page of a published post is closed to search engines by its author's choice, for the post or for the whole
 * blog it is in (ADR-0228). The posts a hidden profile shows to everyone stay open (ADR-0128).
 */
export function isPostClosed(post: Pick<Post, 'noIndex'>, blog: Pick<Profile, 'noIndex'>): boolean {
  return Boolean(post.noIndex || blog.noIndex)
}

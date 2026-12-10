// Where the reader of a post came from (E16-19, FR-STATS, ADR-0251): a coarse kind of the previous page, sent with the
// opening for the author's statistics. Inside the site it is the previous page of the app (`history.state.back`, which
// the router keeps); on a first load, the referrer — only its host is looked at, and neither is sent or stored.
import type { ViewSource } from '../api/views'

// The pages of the app that are feeds: the main ones, top, tags, the person's lists.
const feeds = new Set([
  '',
  'popular',
  'my',
  'new',
  'top',
  'tags',
  'topics',
  'subscriptions',
  'bookmarks',
  'viewed',
  'recommendations',
  'editorial',
])

// The pages of the app with one segment that are neither a feed nor a blog or topic.
const pages = new Set([
  'about',
  'appeals',
  'auth',
  'branch',
  'brand',
  'drafts',
  'login',
  'menu',
  'messages',
  'notifications',
  'onboarding',
  'privacy',
  'profile',
  'rating',
  'reactions',
  'register',
  'rules',
  'settings',
  'stats',
  'tokens',
  'ui',
  'unsubscribe',
  'write',
  'write-preview',
])

const post = /^\/(?:u\/)?[^/]+\/[0-9a-f]{8}-/i
const telegram = /(^|\.)(t\.me|telegram\.me|telegram\.org|telegram\.dog)$/i

/** The kind of the app's page at `path`. */
function pageSource(path: string): ViewSource {
  const clean = path.split(/[?#]/)[0] ?? ''
  if (post.test(clean)) return 'post'
  const [first = '', second] = clean.split('/').filter(Boolean)
  if (first === 'search') return 'search'
  if (feeds.has(first)) return 'feed'
  if (first === 'u') return second ? 'blog' : 'site'
  return pages.has(first) ? 'site' : 'blog'
}

/**
 * The source of an opening: `back` — the app's previous page (`null` on a first load), `referrer` — the page the browser
 * came from, `origin` — the site's own.
 */
export function viewSource(back: unknown, referrer: string, origin: string): ViewSource {
  if (typeof back === 'string' && back.startsWith('/')) return pageSource(back)
  if (!referrer) return 'direct'
  if (referrer.startsWith('android-app://org.telegram')) return 'telegram'
  try {
    const from = new URL(referrer)
    if (from.origin === origin) return pageSource(from.pathname)
    return telegram.test(from.hostname) ? 'telegram' : 'external'
  } catch {
    return 'external'
  }
}

/** The source of an opening on this page, in the browser. */
export function currentViewSource(): ViewSource {
  if (typeof window === 'undefined') return 'direct'
  const state = window.history.state as { back?: unknown } | null
  return viewSource(state?.back ?? null, document.referrer, window.location.origin)
}

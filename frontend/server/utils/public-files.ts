// What the public files of the site share (E17-02, ADR-0208): robots.txt, the sitemap and the RSS feeds. They are the same
// for everyone, so the API is always asked as a guest: a signed-in person's token would put into a cached file what only
// they may read.
import type { H3Event } from 'h3'
import { createApiClient, type ApiClient } from '~/api/client'
import { loadBlogFeed } from '~/api/feeds'
import { forwardedHeaders } from '~/api/forwarded'
import { lookUpProfile } from '~/api/profiles'
import { canonicalOrigin } from '~/utils/share'
import { blogRss, rssItems, rssPath } from '~/utils/rss'

export function guestApiClient(event: H3Event): ApiClient {
  return createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
  })
}

export function siteOrigin(event: H3Event): string {
  return canonicalOrigin(useRuntimeConfig().public.siteUrl, getRequestURL(event).origin)
}

/** The answer with a public file, which caches may keep for `seconds`. */
export function publicFile(event: H3Event, type: string, seconds: number, content: string): string {
  setResponseHeader(event, 'content-type', `${type}; charset=utf-8`)
  setResponseHeader(event, 'cache-control', `public, max-age=${seconds}`)
  return content
}

/** 503: a search engine and a feed reader come again later and keep what they have. */
export function unavailable() {
  return createError({ statusCode: 503, statusMessage: 'Service Unavailable' })
}

/**
 * The RSS feed of the blog or topic `segment` names. One address per feed: an id, a former nickname or the other address
 * form leads to the feed's own one. A hidden blog has no feed, whatever its posts are in the other feeds (ADR-0128).
 */
export async function answerRss(event: H3Event, segment: string) {
  const client = guestApiClient(event)
  const found = await lookUpProfile(client, segment)
  if (found.status === 'error') throw unavailable()
  if (found.status !== 'found' || found.profile.hidden)
    throw createError({ statusCode: 404, statusMessage: 'Not Found' })
  const path = rssPath(found.profile)
  if (path !== getRequestURL(event).pathname) return sendRedirect(event, path, 301)
  const feed = await loadBlogFeed(client, found.profile.id, null, rssItems)
  if (feed.status !== 'found') throw unavailable()
  return publicFile(
    event,
    'application/rss+xml',
    300,
    blogRss(found.profile, feed.page.items, siteOrigin(event)),
  )
}

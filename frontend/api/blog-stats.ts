// The statistics of a blog or a topic (E16-20, FR-STATS, ADR-0252): the openings of its posts by day, the subscribers
// and the posts opened most, for a period the owner chooses — the same periods and Moscow days as a post's statistics
// (api/post-stats.ts, ADR-0251). Only the owner reads them; the call needs their access token, which only the site's
// server holds (ADR-0018), so the browser goes through /bff/blog-stats (server/routes/bff/blog-stats.get.ts). The
// owner downloads the days and the top posts as CSV files made in the browser from the numbers on the page.
import type { ApiClient } from './client'
import type { StatsOutcome, StatsPeriod } from './post-stats'
import { outcome } from './registration'
import type { components } from './schema'

/** GET /api/v1/blogs/{id}/stats. */
export type BlogStats = components['schemas']['BlogStatsView']

/** One day of a blog's statistics, a day by Moscow time. */
export type BlogStatsDay = components['schemas']['BlogStatsDay']

/** One of the posts opened most. */
export type BlogStatsPost = components['schemas']['BlogStatsPost']

export interface BlogStatsApi {
  get(blogId: string, period: StatsPeriod): Promise<StatsOutcome>
}

/** The address of a blog's statistics; `stats` is taken from topics (ADR-0251), so it never names a topic. */
export function blogStatsPath(blogId: string): string {
  return `/stats/blog/${blogId}`
}

/** The call with the owner's token: the site's server makes it. */
export function ownBlogStats(client: ApiClient): BlogStatsApi {
  return {
    get: (id, period) =>
      outcome(() =>
        client.GET('/api/v1/blogs/{id}/stats', {
          params: { path: { id }, query: { from: period.from, to: period.to } },
        }),
      ),
  }
}

/** The call as the browser makes it: through the site's own server, which answers with the API's status. */
export function blogStatsApi(): BlogStatsApi {
  return {
    async get(id, period) {
      // The blog goes last, so a test can name the address of a refused answer by its end.
      const query = new URLSearchParams()
      if (period.from) query.set('from', period.from)
      if (period.to) query.set('to', period.to)
      query.set('id', id)
      try {
        const response = await $fetch.raw(`/bff/blog-stats?${query}`, {
          method: 'GET',
          ignoreResponseError: true,
        })
        return { status: response.status, body: response._data }
      } catch {
        return { status: 0 }
      }
    },
  }
}

// A cell of the file: quoted when it holds the separator, a quote or a line break. A title someone else wrote (a
// topic's posts are by many authors) that starts like a formula is made text, so a spreadsheet never runs it.
function cell(value: string | number): string {
  let text = String(value)
  if (typeof value === 'string' && /^[=+\-@\t\r]/.test(text)) text = `'${text}`
  return /[";\r\n]/.test(text) ? `"${text.replaceAll('"', '""')}"` : text
}

// Semicolons and a byte-order mark, as a spreadsheet with Russian settings opens a file without asking.
function csv(rows: (string | number)[][]): string {
  return `\uFEFF${rows.map((row) => row.map(cell).join(';')).join('\r\n')}\r\n`
}

/** The days of the period as CSV, oldest first; the headers are those of the page. */
export function blogStatsDaysCsv(stats: BlogStats, headers: string[]): string {
  return csv([
    headers,
    ...stats.days.map((day) => [day.day, day.opens, day.impressions, day.readThroughs, day.newSubscribers]),
  ])
}

/** The posts opened most as CSV, in their order. */
export function blogStatsTopCsv(stats: BlogStats, headers: string[]): string {
  return csv([
    headers,
    ...stats.topPosts.map((post, index) => [
      index + 1,
      post.title ?? '',
      post.publishedAt ? post.publishedAt.slice(0, 10) : '',
      post.opens,
      post.impressions,
      post.readThroughs,
      post.postId,
    ]),
  ])
}

/** The name of a downloaded file: what it holds and the period. */
export function blogStatsFileName(what: 'days' | 'top-posts', stats: BlogStats): string {
  return `blog-stats-${what}-${stats.from}-${stats.to}.csv`
}

/** Saves `text` as a file the browser downloads. */
export function downloadCsv(name: string, text: string): void {
  const url = URL.createObjectURL(new Blob([text], { type: 'text/csv;charset=utf-8' }))
  const link = document.createElement('a')
  link.href = url
  link.download = name
  document.body.append(link)
  link.click()
  link.remove()
  setTimeout(() => URL.revokeObjectURL(url), 0)
}

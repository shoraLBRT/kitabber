// The statistics of a post (E16-19, FR-STATS, ADR-0251): impressions in feeds, openings, read-throughs and where the
// readers came from, by day, for a period the author chooses. Only the author (and the co-author) reads them. The call
// needs the author's access token, which only the site's server holds (ADR-0018), so the browser goes through
// /bff/post-stats (server/routes/bff/post-stats.get.ts).
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'
import type { components } from './schema'

export type StatsOutcome = RegistrationOutcome

/** GET /api/v1/posts/{id}/stats. */
export type PostStats = components['schemas']['PostStatsView']

/** One day of the statistics, a day by Moscow time. */
export type PostStatsDay = components['schemas']['PostStatsDay']

/** The longest period the API takes, in days. */
export const maxStatsDays = 366

/** The periods offered at once: the last 7, 30 and 90 days, today included. */
export const statsPresets = [7, 30, 90] as const

/** The sources of an opening the API knows, and `unknown` for the views counted before they were kept. */
export const statsSources = [
  'feed',
  'blog',
  'search',
  'post',
  'site',
  'telegram',
  'external',
  'direct',
  'unknown',
] as const

export type StatsSource = (typeof statsSources)[number]

/** A period of days, `yyyy-MM-dd`, the last one included; both missing — the API's default (30 days). */
export interface StatsPeriod {
  from?: string
  to?: string
}

export interface PostStatsApi {
  get(postId: string, period: StatsPeriod): Promise<StatsOutcome>
}

/** The address of a post's statistics. */
export function statsPath(postId: string): string {
  return `/stats/${postId}`
}

const day = /^\d{4}-\d{2}-\d{2}$/

/** The period of a query, keeping only well-formed days. */
export function statsPeriodOf(query: { from?: unknown; to?: unknown }): StatsPeriod {
  const pick = (value: unknown) => (typeof value === 'string' && day.test(value) ? value : undefined)
  return { from: pick(query.from), to: pick(query.to) }
}

/** The call with the author's token: the site's server makes it. */
export function ownPostStats(client: ApiClient): PostStatsApi {
  return {
    get: (id, period) =>
      outcome(() =>
        client.GET('/api/v1/posts/{id}/stats', {
          params: { path: { id }, query: { from: period.from, to: period.to } },
        }),
      ),
  }
}

/** The call as the browser makes it: through the site's own server, which answers with the API's status. */
export function postStatsApi(): PostStatsApi {
  return {
    async get(id, period) {
      // The post goes last, so a test can name the address of a refused answer by its end.
      const query = new URLSearchParams()
      if (period.from) query.set('from', period.from)
      if (period.to) query.set('to', period.to)
      query.set('id', id)
      try {
        const response = await $fetch.raw(`/bff/post-stats?${query}`, {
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

/** The days of `from`…`to`, `yyyy-MM-dd`, both included; for the period of a preset ending `today`. */
export function presetPeriod(days: number, today: string): Required<StatsPeriod> {
  const end = new Date(`${today}T00:00:00Z`)
  const start = new Date(end.getTime() - (days - 1) * 86_400_000)
  return { from: start.toISOString().slice(0, 10), to: today }
}

/** Today by Moscow time, as the API counts days, `yyyy-MM-dd`. */
export function moscowToday(now: Date = new Date()): string {
  return new Date(now.getTime() + 3 * 3_600_000).toISOString().slice(0, 10)
}

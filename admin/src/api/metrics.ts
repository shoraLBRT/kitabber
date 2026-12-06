// The API call of «Метрики» (#188, ADR-0199): GET /api/v1/admin/metrics?from=&to= answers the registrations, the posts,
// the review queue's load and the moderation's reaction time over a period of whole UTC days (both ends inclusive, at
// most 366 days), in total and by day. An admin's (metrics.view).
import type { ApiClient, components } from './client'
import type { Change } from './topics'

export type PlatformMetrics = components['schemas']['PlatformMetricsView']
export type MetricsDay = components['schemas']['MetricsDayView']

/** The longest period, in days, as the API checks it. */
export const maxPeriodDays = 366

/** The periods the panel offers at once, in days. */
export const presets = [7, 30, 90, 365] as const

/** The date `YYYY-MM-DD` of the UTC day of `at`. */
export function isoDay(at: Date): string {
  return at.toISOString().slice(0, 10)
}

/** The period of the last `days` days up to the UTC day of `now`, today included. */
export function lastDays(days: number, now: Date): { from: string; to: string } {
  const from = new Date(now.getTime() - (days - 1) * 86_400_000)
  return { from: isoDay(from), to: isoDay(now) }
}

/** What is wrong with a period the admin typed; `undefined` when it is right. */
export function periodProblem(from: string, to: string): string | undefined {
  if (!/^\d{4}-\d{2}-\d{2}$/.test(from) || !/^\d{4}-\d{2}-\d{2}$/.test(to)) return 'Укажите обе даты.'
  const days = (Date.parse(`${to}T00:00:00Z`) - Date.parse(`${from}T00:00:00Z`)) / 86_400_000 + 1
  if (Number.isNaN(days)) return 'Укажите обе даты.'
  if (days < 1) return 'Начало периода позже его конца.'
  if (days > maxPeriodDays) return `Период — не длиннее ${maxPeriodDays} дней.`
  return undefined
}

/** A reaction time in seconds as words: «3 мин», «2 ч 5 мин», «1 д 4 ч»; «—» without decisions. */
export function durationText(seconds: number | null | undefined): string {
  if (seconds === null || seconds === undefined) return '—'
  if (seconds < 60) return `${seconds} с`
  const minutes = Math.round(seconds / 60)
  if (minutes < 60) return `${minutes} мин`
  const hours = Math.floor(minutes / 60)
  if (hours < 24) return minutes % 60 ? `${hours} ч ${minutes % 60} мин` : `${hours} ч`
  const days = Math.floor(hours / 24)
  return hours % 24 ? `${days} д ${hours % 24} ч` : `${days} д`
}

/** What a refusal means to the admin. */
export function refusalText(code: string, message?: string): string {
  switch (code) {
    case '400':
      return message ?? 'Период указан неверно.'
    case '403':
      return 'Сводку метрик видит только администратор.'
    default:
      return message ?? 'Метрики не загрузились.'
  }
}

/** The metrics of the days `from` to `to`, both inclusive. */
export async function platformMetrics(
  api: ApiClient,
  from: string,
  to: string,
): Promise<Change<PlatformMetrics>> {
  const { data, error, response } = await api.GET('/api/v1/admin/metrics', {
    params: { query: { from, to } },
  })
  if (data) return { ok: true, value: data }
  const problem = error as { code?: string; detail?: string; errors?: Record<string, string[]> } | undefined
  const first = problem?.errors ? Object.values(problem.errors).flat()[0] : undefined
  return {
    ok: false,
    code: problem?.code && response.status !== 400 ? problem.code : String(response.status),
    message: first ?? problem?.detail,
  }
}

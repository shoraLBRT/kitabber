// The API call of the funnels in «Метрики» (E17-09, ADR-0268): GET /api/v1/admin/funnels?from=&to= answers the sign-up
// and publishing funnels over a period of whole UTC days — for every step, the attempts that passed every step before
// it and the attempts that reached it at all. The steps come only from visitors who allowed analytics. An admin's
// (metrics.view), with the same period as the metrics.
import type { ApiClient, components } from './client'
import type { Change } from './topics'

export type Funnels = components['schemas']['FunnelsView']
export type Funnel = components['schemas']['FunnelView']

const funnelNames: Record<string, string> = {
  signup: 'Регистрация',
  publishing: 'Публикация',
}

const stepNames: Record<string, string> = {
  opened: 'Открыли регистрацию',
  'code-sent': 'Получили код',
  confirmed: 'Подтвердили почту',
  onboarded: 'Прошли знакомство',
  'editor-opened': 'Открыли редактор',
  'draft-saved': 'Сохранили черновик',
  published: 'Опубликовали пост',
}

/** The name of a funnel for the admin; an unknown one as the API calls it. */
export function funnelName(funnel: string): string {
  return funnelNames[funnel] ?? funnel
}

/** The name of a step for the admin; an unknown one as the API calls it. */
export function stepName(step: string): string {
  return stepNames[step] ?? step
}

/** `part` as a share of `whole`, in whole percent: «40 %»; «—» when there is no whole. */
export function shareText(part: number, whole: number): string {
  return whole > 0 ? `${Math.round((part / whole) * 100)} %` : '—'
}

/** Whether no step of any funnel came in the period. */
export function isEmpty(funnels: Funnels): boolean {
  return funnels.funnels.every((f) => f.steps.every((s) => s.reached === 0))
}

/** The funnels of the days `from` to `to`, both inclusive. */
export async function loadFunnels(api: ApiClient, from: string, to: string): Promise<Change<Funnels>> {
  const { data, error, response } = await api.GET('/api/v1/admin/funnels', {
    params: { query: { from, to } },
  })
  if (data && Array.isArray(data.funnels)) return { ok: true, value: data }
  const problem = error as { code?: string; detail?: string } | undefined
  return {
    ok: false,
    code: String(response.status),
    message: response.status === 403 ? 'Воронки видит только администратор.' : problem?.detail,
  }
}

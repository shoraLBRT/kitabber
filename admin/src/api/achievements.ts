// The API calls of «Ачивки» (#686, ADR-0260): the rules of the achievements an admin edits without a release
// (achievements.manage). The API checks the right and every field again; the panel only spares a round trip.
import type { ApiClient, components } from './client'
import { failure, type Change } from './topics'

export type AchievementRule = components['schemas']['AdminAchievementView']
export type RuleInput = components['schemas']['AchievementRuleInput']
export type NewRuleInput = components['schemas']['NewAchievementRuleInput']

/** What a rule may count: only what the platform counts already (ADR-0260). */
export const metrics: { code: string; title: string }[] = [
  { code: 'posts_published', title: 'Опубликованные посты' },
  { code: 'comments_written', title: 'Написанные комментарии' },
  { code: 'subscribers_gained', title: 'Подписчики личного блога' },
]

export const metricTitle = (code: string) => metrics.find((m) => m.code === code)?.title ?? code

/** The limits of a rule, as the API checks them. */
export const limits = { key: 64, title: 100, description: 300, threshold: 1_000_000, position: 999 }

const key = /^[a-z][a-z0-9-]{1,63}$/
const within = (value: number, max: number) => Number.isInteger(value) && value >= 1 && value <= max
const fits = (text: string, max: number) => text.trim().length >= 1 && text.trim().length <= max

/** A rule as a form holds it: an emptied number field is an empty string. */
export interface RuleDraft {
  title: string
  description: string
  threshold: number | string
  position: number | string
  enabled: boolean
}

export interface NewRuleDraft extends RuleDraft {
  key: string
  metric: string
}

/** The body of an edit: the texts trimmed, the numbers as numbers (an emptied field is 0, which no field takes). */
export const inputOf = (draft: RuleDraft) => ({
  title: draft.title.trim(),
  description: draft.description.trim(),
  threshold: Number(draft.threshold),
  position: Number(draft.position),
  enabled: draft.enabled,
})

/** Why an edit would not be taken, by field; empty when it looks right. */
export function ruleProblems(draft: RuleDraft): Record<string, string> {
  const problems: Record<string, string> = {}
  if (!fits(draft.title, limits.title)) problems.title = `Название — от 1 до ${limits.title} символов.`
  if (!fits(draft.description, limits.description))
    problems.description = `Описание — от 1 до ${limits.description} символов.`
  if (!within(Number(draft.threshold), limits.threshold))
    problems.threshold = `Порог — целое число от 1 до ${limits.threshold}.`
  if (!within(Number(draft.position), limits.position))
    problems.position = `Место — целое число от 1 до ${limits.position}.`
  return problems
}

/** Why a new rule would not be taken, by field; empty when it looks right. */
export function newRuleProblems(draft: NewRuleDraft): Record<string, string> {
  const problems = ruleProblems(draft)
  if (!key.test(draft.key.trim()))
    problems.key = `Ключ — от 2 до ${limits.key} строчных латинских букв, цифр и дефисов, первая — буква.`
  if (!metrics.some((m) => m.code === draft.metric)) problems.metric = 'Выберите, что считать.'
  return problems
}

/** The rules in the showcase's order, as the API lists them. */
export const inOrder = (rules: readonly AchievementRule[]) =>
  [...rules].sort((a, b) => a.position - b.position || a.key.localeCompare(b.key))

/** Every rule, the ones turned off too. */
export async function achievementRules(api: ApiClient): Promise<Change<AchievementRule[]>> {
  const { data, error, response } = await api.GET('/api/v1/admin/achievements')
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function updateRule(
  api: ApiClient,
  ruleKey: string,
  draft: RuleDraft,
): Promise<Change<AchievementRule>> {
  const { data, error, response } = await api.PUT('/api/v1/admin/achievements/{key}', {
    params: { path: { key: ruleKey } },
    body: inputOf(draft),
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function addRule(api: ApiClient, draft: NewRuleDraft): Promise<Change<AchievementRule>> {
  const { data, error, response } = await api.POST('/api/v1/admin/achievements', {
    body: { ...inputOf(draft), key: draft.key.trim(), metric: draft.metric },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

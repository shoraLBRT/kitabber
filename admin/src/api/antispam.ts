// The API calls of «Проверка» and «Антиспам» (#537, ADR-0175) over the antispam API (ADR-0172, ADR-0173): the review
// queue by pages and its decisions (review.queue), the lists with their entries and actions (antispam.manage, an
// admin's). The API checks every right again; the panel only hides what the account may not do.
import type { ApiClient, components } from './client'

export type ReviewItem = components['schemas']['ReviewItemView']
export type ReviewPage = components['schemas']['CursorPageOfReviewItemView']
export type SpamList = components['schemas']['SpamListView']
export type SpamEntry = components['schemas']['SpamListEntryView']

export type Decision = 'approve' | 'reject'
export type SpamAction = 'reject' | 'review'

/** A change that worked, or the problem code (the status when the API gave none) and the API's message, if any. */
export type Change<T = undefined> = { ok: true; value: T } | { ok: false; code: string; message?: string }

/** How many items a page of the queue holds. */
export const reviewPageSize = 20

/** The account id of a guest comment, which has no account (ADR-0173). */
export const guestAccount = '00000000-0000-0000-0000-000000000000'

/** The lists in the order of the tabs, with what an entry of each is (ADR-0172, ADR-0173). */
export const spamLists = [
  { list: 'stop_word', title: 'Стоп-фразы', hint: 'Слово или фраза; «*» в конце — начало последнего слова.' },
  { list: 'spam_domain', title: 'Спам-домены', hint: 'Домен, например spam.example; поддомены тоже.' },
  { list: 'shortener', title: 'Сокращатели', hint: 'Домен сервиса коротких ссылок.' },
  { list: 'profanity', title: 'Мат', hint: 'Одно слово или корень: слово, корень*, *корень или *корень*.' },
  {
    list: 'insult',
    title: 'Оскорбления',
    hint: 'Одно слово или корень: слово, корень*, *корень или *корень*.',
  },
  {
    list: 'profanity_allow',
    title: 'Исключения',
    hint: 'Обычное слово, которое фильтр лексики принимал бы за мат или оскорбление.',
  },
] as const

export type SpamListKind = (typeof spamLists)[number]['list']

/** Whether a list has an action: the exceptions have none. */
export const hasAction = (list: string) => list !== 'profanity_allow'

/** The longest entry the API takes. */
export const entryMaxLength = 200

const lexicon = new Set(['profanity', 'insult', 'profanity_allow'])
const domain =
  /^(?:[\p{L}\p{N}](?:[\p{L}\p{N}-]{0,61}[\p{L}\p{N}])?\.)+\p{L}(?:[\p{L}\p{N}-]{0,61}[\p{L}\p{N}])?$/u

/** The host of a domain or a link as the lists keep it, roughly as the API reads it; null when it is not a domain. */
function hostOf(value: string): string | null {
  let host = value.trim().toLowerCase()
  const scheme = host.indexOf('://')
  if (scheme >= 0) host = host.slice(scheme + 3)
  host = host.split(/[/?#:]/)[0] ?? ''
  host = host.slice(host.lastIndexOf('@') + 1).replace(/^\.+|\.+$/g, '')
  if (host.startsWith('www.')) host = host.slice(4)
  return domain.test(host) ? host : null
}

/**
 * Why the value would not be taken into the list, as the API says it; null when it looks right. The API is the
 * judge (it normalises the value and may still refuse it); this only spares a round trip for an obvious mistake.
 */
export function entryProblem(list: string, value: string): string | null {
  const trimmed = value.trim()
  if (trimmed.length === 0) return 'Введите значение.'
  if (trimmed.length > entryMaxLength) return `Не длиннее ${entryMaxLength} символов.`
  if (lexicon.has(list)) {
    return /^\*?\p{L}{2,}\*?$/u.test(trimmed)
      ? null
      : 'Одно слово из букв, не короче двух: слово, корень*, *корень или *корень*.'
  }
  if (list === 'stop_word') {
    return /[\p{L}\p{N}]/u.test(trimmed) ? null : `Слово или фраза до ${entryMaxLength} символов.`
  }
  return hostOf(trimmed) ? null : 'Домен, например spam.example.'
}

const reasonTitles: Record<string, string> = {
  stop_word: 'Стоп-фраза',
  spam_domain: 'Спам-домен',
  shortener: 'Сокращатель ссылок',
  profanity: 'Мат',
  insult: 'Оскорбление',
  duplicate: 'Повтор текста',
}

/** A reason of the queue (`stop_word: казино`) as the panel shows it: the list's name and what matched. */
export function reasonTitle(reason: string): string {
  const at = reason.indexOf(':')
  const kind = at < 0 ? reason : reason.slice(0, at)
  const title = reasonTitles[kind.trim()] ?? kind.trim()
  const authors = /^duplicate:\s*(\d+) authors$/.exec(reason)
  if (authors) return `${title} у ${authors[1]} авторов`
  return at < 0 ? title : `${title}: ${reason.slice(at + 1).trim()}`
}

function failure(response: Response, error: unknown): { ok: false; code: string; message?: string } {
  const problem = error as { code?: string; errors?: Record<string, string[]> } | undefined
  const message = Object.values(problem?.errors ?? {})[0]?.[0]
  return { ok: false, code: problem?.code ?? String(response.status), message }
}

/** One page of the pending items, oldest first. */
export async function reviewQueue(api: ApiClient, cursor?: string | null): Promise<Change<ReviewPage>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/review', {
    params: { query: { cursor: cursor ?? undefined, limit: reviewPageSize } },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function decide(api: ApiClient, id: string, decision: Decision): Promise<Change> {
  const path =
    decision === 'approve'
      ? '/api/v1/moderation/review/{id}/approve'
      : '/api/v1/moderation/review/{id}/reject'
  const { error, response } = await api.POST(path, { params: { path: { id } } })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

/** The lists with their actions, entries and built-in values. */
export async function antispamLists(api: ApiClient): Promise<Change<SpamList[]>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/antispam')
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function addEntry(api: ApiClient, list: string, value: string): Promise<Change<SpamEntry>> {
  const { data, error, response } = await api.POST('/api/v1/moderation/antispam/{list}/entries', {
    params: { path: { list } },
    body: { value: value.trim() },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function removeEntry(api: ApiClient, list: string, id: string): Promise<Change> {
  const { error, response } = await api.DELETE('/api/v1/moderation/antispam/{list}/entries/{id}', {
    params: { path: { list, id } },
  })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

export async function setAction(api: ApiClient, list: string, action: SpamAction): Promise<Change> {
  const { error, response } = await api.PUT('/api/v1/moderation/antispam/settings/{list}', {
    params: { path: { list } },
    body: { action },
  })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

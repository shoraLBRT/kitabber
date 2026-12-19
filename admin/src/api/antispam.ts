// The API calls of «Проверка» and «Антиспам» (#537, ADR-0175) over the antispam API (ADR-0172, ADR-0173): the review
// queue by pages and its decisions (review.queue), the lists with their entries and actions (antispam.manage, an
// admin's). The API checks every right again; the panel only hides what the account may not do.
import type { ApiClient, components } from './client'

export type ReviewItem = components['schemas']['ReviewItemView']
export type ReviewPage = components['schemas']['CursorPageOfReviewItemView']
export type SpamList = components['schemas']['SpamListView']
export type SpamEntry = components['schemas']['SpamListEntryView']

export type ReviewCard = components['schemas']['ReviewItemCardView']
export type ReviewStats = components['schemas']['ReviewStats']

/** «Одобрить», «Скрыть», «Удалить» (#162, ADR-0177); «Удалить» is the API's `reject`. */
export type Decision = 'approve' | 'hide' | 'reject'
export type SpamAction = 'reject' | 'review' | 'flag'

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
  image_risk: 'Классификатор изображений',
  premoderation: 'Первые посты нового автора',
  mailing: 'Один текст многим людям',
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
/** The pending items oldest first, or with `status` the decided ones newest first, such as the hidden (#620). */
export async function reviewQueue(
  api: ApiClient,
  cursor?: string | null,
  status?: 'hidden',
): Promise<Change<ReviewPage>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/review', {
    params: { query: { cursor: cursor ?? undefined, limit: reviewPageSize, status } },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

const decisionPaths = {
  approve: '/api/v1/moderation/review/{id}/approve',
  hide: '/api/v1/moderation/review/{id}/hide',
  reject: '/api/v1/moderation/review/{id}/reject',
} as const

export async function decide(api: ApiClient, id: string, decision: Decision): Promise<Change> {
  const { error, response } = await api.POST(decisionPaths[decision], { params: { path: { id } } })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

/**
 * «Вернуть» (#620, ADR-0274): shows a comment the queue hid; the journal records it and its author is told. A hidden
 * post is returned from its sanctions instead.
 */
export async function restore(api: ApiClient, id: string): Promise<Change> {
  const { error, response } = await api.POST('/api/v1/moderation/review/{id}/restore', {
    params: { path: { id } },
  })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

/** An item with its whole text and the context of its author (#162). */
export async function reviewCard(api: ApiClient, id: string): Promise<Change<ReviewCard>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/review/{id}', {
    params: { path: { id } },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

/** The pace of the queue: what waits, and the average time to a decision over the last days (#162). */
export async function reviewStats(api: ApiClient): Promise<Change<ReviewStats>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/review/stats')
  return data ? { ok: true, value: data } : failure(response, error)
}

/** A span of seconds as the panel says it: «45 с», «12 мин», «3 ч 5 мин», «2 дн 4 ч». */
export function duration(seconds: number): string {
  const s = Math.max(0, Math.round(seconds))
  if (s < 60) return `${s} с`
  const minutes = Math.floor(s / 60)
  if (minutes < 60) return `${minutes} мин`
  const hours = Math.floor(minutes / 60)
  if (hours < 24) return minutes % 60 ? `${hours} ч ${minutes % 60} мин` : `${hours} ч`
  const days = Math.floor(hours / 24)
  return hours % 24 ? `${days} дн ${hours % 24} ч` : `${days} дн`
}

/**
 * The decision a key stands for in «Проверка» (#162): A, H and D by their place on the keyboard, so a Russian layout
 * works too. Null for any other key.
 */
export function decisionOfKey(code: string): Decision | null {
  return code === 'KeyA' ? 'approve' : code === 'KeyH' ? 'hide' : code === 'KeyD' ? 'reject' : null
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

/** The actions of the lists in words. */
const actionTitles: Record<string, string> = { reject: 'отклонять', review: 'на проверку', flag: 'помечать' }

/**
 * A line of the moderators' journal that records an edit of the lists (E15-23, ADR-0179) in words: «Стоп-фразы:
 * добавлено «казино»», «… удалено …» or «… действие — на проверку»; `null` for any other line. The list is the line's
 * reason, the entry or the action its note.
 */
export function spamListLine(line: {
  kind: string
  action: string
  reason?: string | null
  note?: string | null
}): string | null {
  if (line.kind !== 'antispam_entry' && line.kind !== 'antispam_action') return null
  const list = spamLists.find((l) => l.list === line.reason)?.title ?? line.reason ?? '—'
  const note = line.note ?? ''
  if (line.kind === 'antispam_action') return `${list}: действие — ${actionTitles[note] ?? note}`
  return `${list}: ${line.action === 'lifted' ? 'удалено' : 'добавлено'} «${note}»`
}

// The API calls of «Темы» and «Справочники» (#168, ADR-0176): the topics with their hiding, renaming, merging and
// change of owner (topics.manage), and the directory of reactions (dictionaries.manage); both are an admin's. The API
// checks every right again; the panel only hides what the account may not do.
import type { ApiClient, components } from './client'

export type AdminTopic = components['schemas']['AdminTopicView']
export type AdminTopicPage = components['schemas']['CursorPageOfAdminTopicView']
export type ReactionEntry = components['schemas']['AdminReactionSetEntry']

/** A change that worked, or the problem code (the status when the API gave none) and the API's message, if any. */
export type Change<T = undefined> =
  { ok: true; value: T } | { ok: false; code: string; message?: string; errors?: Record<string, string[]> }

/** How many topics a page of the list holds. */
export const topicPageSize = 20

/** The longest search the API takes. */
export const topicQueryMaxLength = 64

/** The rules of a topic's name and address, as the API checks them (ADR-0084). */
export const nameMinLength = 2
export const nameMaxLength = 25
const nickname = /^[a-z][a-z0-9_]{2,31}$/

/** The longest name of a reaction and the highest place in the set (ADR-0176). */
export const reactionTitleMaxLength = 40
export const reactionMaxPosition = 99

/**
 * Why the name and the address would not be taken, by field, as the API says it; empty when they look right. The
 * API is the judge (stop words, a name or an address taken); this only spares a round trip for an obvious mistake.
 */
export function renameProblems(name: string, address: string): Record<string, string> {
  const problems: Record<string, string> = {}
  const trimmed = name.trim()
  if (trimmed.length < nameMinLength || trimmed.length > nameMaxLength) {
    problems.name = `Название — от ${nameMinLength} до ${nameMaxLength} символов.`
  }
  if (!nickname.test(address.trim().replace(/^[/@]/, '').toLowerCase())) {
    problems.nickname = 'Адрес — от 3 до 32 латинских букв, цифр и _, начинается с буквы.'
  }
  return problems
}

/** Why the entry of the reactions would not be taken, by field; empty when it looks right. */
export function reactionProblems(title: string, position: number): Record<string, string> {
  const problems: Record<string, string> = {}
  const trimmed = title.trim()
  if (trimmed.length === 0 || trimmed.length > reactionTitleMaxLength) {
    problems.title = `Название — от 1 до ${reactionTitleMaxLength} символов.`
  }
  if (!Number.isInteger(position) || position < 1 || position > reactionMaxPosition) {
    problems.position = `Место — от 1 до ${reactionMaxPosition}.`
  }
  return problems
}

/** The owner of a topic as the card names them: the blog's name, else its nickname, else the account id. */
export function ownerName(topic: Pick<AdminTopic, 'owner'>): string {
  const owner = topic.owner
  if (!owner) return 'Без владельца'
  return owner.name ?? (owner.nickname ? `@${owner.nickname}` : owner.accountId)
}

/** The answer of a refused change: the problem code, the first message and the errors by field. */
export function failure(
  response: Response,
  error: unknown,
): { ok: false; code: string; message?: string; errors?: Record<string, string[]> } {
  const problem = error as { code?: string; detail?: string; errors?: Record<string, string[]> } | undefined
  const message = Object.values(problem?.errors ?? {})[0]?.[0] ?? problem?.detail
  return { ok: false, code: problem?.code ?? String(response.status), message, errors: problem?.errors }
}

/** One page of the topics, newest first, by a part of the name or the address. */
export async function topics(
  api: ApiClient,
  query: string,
  cursor?: string | null,
): Promise<Change<AdminTopicPage>> {
  const q = query.trim()
  const { data, error, response } = await api.GET('/api/v1/admin/topics', {
    params: { query: { q: q || undefined, cursor: cursor ?? undefined, limit: topicPageSize } },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function topic(api: ApiClient, id: string): Promise<Change<AdminTopic>> {
  const { data, error, response } = await api.GET('/api/v1/admin/topics/{id}', { params: { path: { id } } })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function setHidden(api: ApiClient, id: string, hidden: boolean): Promise<Change<AdminTopic>> {
  const { data, error, response } = await api.PUT('/api/v1/admin/topics/{id}/visibility', {
    params: { path: { id } },
    body: { hidden },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function rename(
  api: ApiClient,
  id: string,
  name: string,
  address: string,
): Promise<Change<AdminTopic>> {
  const { data, error, response } = await api.PUT('/api/v1/admin/topics/{id}/name', {
    params: { path: { id } },
    body: { name: name.trim(), nickname: address.trim().replace(/^\//, '') },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function merge(api: ApiClient, id: string, intoTopicId: string): Promise<Change<AdminTopic>> {
  const { data, error, response } = await api.POST('/api/v1/admin/topics/{id}/merge', {
    params: { path: { id } },
    body: { intoTopicId },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function changeOwner(api: ApiClient, id: string, nickname: string): Promise<Change<AdminTopic>> {
  const { data, error, response } = await api.PUT('/api/v1/admin/topics/{id}/owner', {
    params: { path: { id } },
    body: { nickname: nickname.trim() },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

/** Every entry of the directory of reactions, the ones not offered too, in their order. */
export async function reactionSet(api: ApiClient): Promise<Change<ReactionEntry[]>> {
  const { data, error, response } = await api.GET('/api/v1/admin/dictionaries/reactions')
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function updateReaction(
  api: ApiClient,
  code: string,
  entry: { title: string; position: number; enabled: boolean },
): Promise<Change<ReactionEntry>> {
  const { data, error, response } = await api.PUT('/api/v1/admin/dictionaries/reactions/{code}', {
    params: { path: { code } },
    body: { ...entry, title: entry.title.trim() },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

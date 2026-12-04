// The API calls of «Требования закона» (#179, ADR-0191): an admin blocks a post on a request of an authority with its
// ground — who asked and the document — under posts.legal.block. The post answers 451 on the site to everyone, the
// ground goes to the moderators' journal, and the author is told. Lifting brings the post back.
import type { ApiClient, components } from './client'
import type { Change } from './topics'

export type LegalBlock = components['schemas']['SanctionView']

/** The limits of the ground, as the API checks them (ADR-0191). */
export const authorityMaxLength = 200
export const documentMaxLength = 500
export const noteMaxLength = 1000

const uuid = /[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}/i

/**
 * The post a field names: its id, or a link to it on the site (`/u/<blog>/<id>-<slug>`, `/<topic>/<id>-<slug>`), whose
 * last segment begins with the id. `null` when there is none.
 */
export function postIdOf(value: string): string | null {
  const text = value.trim()
  const last = text.split(/[?#]/)[0]!.replace(/\/+$/, '').split('/').at(-1) ?? ''
  return uuid.exec(last)?.[0]?.toLowerCase() ?? null
}

export interface LegalBlockForm {
  post: string
  authority: string
  document: string
  note: string
}

export const emptyForm = (): LegalBlockForm => ({ post: '', authority: '', document: '', note: '' })

/** Why the form would not be taken, by field; empty when it looks right. */
export function blockProblems(form: LegalBlockForm): Record<string, string> {
  const problems: Record<string, string> = {}
  if (!postIdOf(form.post)) problems.post = 'Вставьте ссылку на пост или его идентификатор.'
  const authority = form.authority.trim()
  if (!authority) problems.authority = 'Укажите, кто требует.'
  else if (authority.length > authorityMaxLength)
    problems.authority = `Не длиннее ${authorityMaxLength} символов.`
  const document = form.document.trim()
  if (!document) problems.document = 'Укажите документ требования.'
  else if (document.length > documentMaxLength)
    problems.document = `Не длиннее ${documentMaxLength} символов.`
  if (form.note.trim().length > noteMaxLength) problems.note = `Не длиннее ${noteMaxLength} символов.`
  return problems
}

function failure(response: Response, error: unknown): { ok: false; code: string; message?: string } {
  const problem = error as { code?: string; detail?: string; errors?: Record<string, string[]> } | undefined
  const message = Object.values(problem?.errors ?? {})[0]?.[0] ?? problem?.detail
  return { ok: false, code: problem?.code ?? String(response.status), message }
}

/** What a refusal means to the admin. */
export function refusalText(code: string, message?: string): string {
  switch (code) {
    case 'moderation.post_not_found':
      return 'Такого поста нет.'
    case 'moderation.post_deleted':
      return 'Пост удалён — скрывать нечего.'
    case 'moderation.already_applied':
      return 'Пост уже скрыт по требованию.'
    case 'moderation.not_applied':
      return 'Пост уже не скрыт.'
    case '403':
      return 'Скрывать посты по требованию закона может только администратор.'
    default:
      return message ?? 'Не получилось.'
  }
}

/** The blocks that hold, newest first. */
export async function legalBlocks(api: ApiClient): Promise<Change<LegalBlock[]>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/legal-blocks')
  return data ? { ok: true, value: data } : failure(response, error)
}

/** Blocks the post of the form with its ground. */
export async function block(api: ApiClient, form: LegalBlockForm): Promise<Change<LegalBlock>> {
  const note = form.note.trim()
  const { data, error, response } = await api.POST('/api/v1/moderation/posts/{postId}/legal-block', {
    params: { path: { postId: postIdOf(form.post)! } },
    body: { authority: form.authority.trim(), document: form.document.trim(), note: note || null },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

/** Lifts the block of a post. */
export async function lift(api: ApiClient, postId: string): Promise<Change> {
  const { error, response } = await api.DELETE('/api/v1/moderation/posts/{postId}/legal-block', {
    params: { path: { postId } },
  })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

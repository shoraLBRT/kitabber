// The API calls of «Предупреждения» (#187, ADR-0198): a platform moderator (posts.warn) puts a warning with an
// explanation over a post — the site shows it above the post on its page and on its feed card — changes its text and
// takes it off. Each change goes to the moderators' journal; the list is GET /api/v1/moderation/warnings.
import type { ApiClient, components } from './client'
import type { Change } from './topics'
import { postIdOf } from './legal-blocks'

export type WarnedPost = components['schemas']['WarnedPost']

/** The longest explanation, as the API checks it. */
export const warningMaxLength = 500

function failure(response: Response, error: unknown): { ok: false; code: string; message?: string } {
  const problem = error as { code?: string; detail?: string } | undefined
  return { ok: false, code: problem?.code ?? String(response.status), message: problem?.detail }
}

/** What a refusal means to the moderator. */
export function refusalText(code: string, message?: string): string {
  switch (code) {
    case 'moderation.post_not_found':
      return 'Такого поста нет.'
    case 'moderation.post_deleted':
      return 'Пост удалён.'
    case 'moderation.not_applicable':
      return 'Репост не предупреждают: поставьте предупреждение на исходный пост.'
    case '400':
      return 'Напишите пояснение не длиннее 500 символов.'
    case '403':
      return 'Это может только модератор платформы.'
    default:
      return message ?? 'Не получилось.'
  }
}

/** The problems of the form: the post it names and the explanation. */
export function warningProblems(post: string, text: string): { post?: string; text?: string } {
  const problems: { post?: string; text?: string } = {}
  if (!postIdOf(post)) problems.post = 'Вставьте ссылку на пост или его идентификатор.'
  const trimmed = text.trim()
  if (!trimmed) problems.text = 'Напишите пояснение.'
  else if (trimmed.length > warningMaxLength) problems.text = `Не длиннее ${warningMaxLength} символов.`
  return problems
}

/** The posts under a warning, newest warning first. */
export async function warnedPosts(api: ApiClient): Promise<Change<WarnedPost[]>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/warnings')
  return data ? { ok: true, value: data } : failure(response, error)
}

/** Puts the warning `text` over the post `postId`, or takes it off when `text` is `null`. */
export async function setWarning(api: ApiClient, postId: string, text: string | null): Promise<Change> {
  const path = '/api/v1/moderation/posts/{postId}/warning'
  const params = { path: { postId } }
  const { error, response } =
    text === null
      ? await api.DELETE(path, { params })
      : await api.PUT(path, { params, body: { text: text.trim() } })
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

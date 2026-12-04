// The API calls of «Редакция» (#183, ADR-0194): the editorial staff marks a post a material of the platform
// («материал редакции», editorial.publish) and pins one post at the top of the site's main feeds («Свежее» and
// «Популярное», home.pin) until the pin is taken off. Each action goes to the moderators' journal; the list is
// GET /api/v1/moderation/editorial, the pinned post first.
import type { ApiClient, components } from './client'
import type { Change } from './topics'
import { postIdOf } from './legal-blocks'

export type EditorialPost = components['schemas']['EditorialPost']

/** What a form does with the post it names. */
export type EditorialAction = 'mark' | 'pin'

function failure(response: Response, error: unknown): { ok: false; code: string; message?: string } {
  const problem = error as { code?: string; detail?: string } | undefined
  return { ok: false, code: problem?.code ?? String(response.status), message: problem?.detail }
}

/** What a refusal means to the editor. */
export function refusalText(code: string, message?: string): string {
  switch (code) {
    case 'moderation.post_not_found':
      return 'Такого поста нет.'
    case 'moderation.post_deleted':
      return 'Пост удалён.'
    case 'moderation.not_applicable':
      return 'Закрепить можно только опубликованный пост, не репост.'
    case '403':
      return 'Это может только редакция.'
    default:
      return message ?? 'Не получилось.'
  }
}

/** The post the field names, or the problem with it. */
export function postProblem(value: string): string | null {
  return postIdOf(value) ? null : 'Вставьте ссылку на пост или его идентификатор.'
}

/** The pinned post, then the materials of the platform, newest mark first. */
export async function editorialPosts(api: ApiClient): Promise<Change<EditorialPost[]>> {
  const { data, error, response } = await api.GET('/api/v1/moderation/editorial')
  return data ? { ok: true, value: data } : failure(response, error)
}

/** Puts (`on`) or takes off the mark or the pin of the post `postId`. */
export async function setEditorial(
  api: ApiClient,
  action: EditorialAction,
  postId: string,
  on: boolean,
): Promise<Change> {
  const options = { params: { path: { postId } } }
  const path =
    action === 'mark'
      ? '/api/v1/moderation/posts/{postId}/editorial'
      : '/api/v1/moderation/posts/{postId}/home-pin'
  const { error, response } = on ? await api.PUT(path, options) : await api.DELETE(path, options)
  return response.ok ? { ok: true, value: undefined } : failure(response, error)
}

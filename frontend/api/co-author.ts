// The co-author of a post (E07-13, FR-POST, ADR-0232): the author of a published post invites one person by the nickname
// of their blog; the person accepts or declines on the post's page. The invitation shows nothing to anyone else. The
// calls need the person's access token, which only the site's server holds (ADR-0018), so the browser goes through
// /bff/co-author (server/routes/bff/co-author.post.ts).
import type { ApiClient } from './client'
import type { Post } from './posts'
import { blogTitle } from './profiles'
import { outcome, type RegistrationOutcome } from './registration'
import { t } from '../i18n'

export type CoAuthorOutcome = RegistrationOutcome

export interface CoAuthorApi {
  /** The author invites the person with this nickname; 200 with the post and the invitation that waits. */
  invite(postId: string, nickname: string): Promise<CoAuthorOutcome>
  /** The invited person accepts; 200 with the post and its co-author. */
  accept(postId: string): Promise<CoAuthorOutcome>
  /** The author withdraws or removes, the invited person declines, the co-author leaves; 204. */
  remove(postId: string): Promise<CoAuthorOutcome>
}

/** The API calls with the person's token: the site's server makes them. */
export function ownCoAuthor(client: ApiClient): CoAuthorApi {
  return {
    invite: (id, nickname) =>
      outcome(() =>
        client.PUT('/api/v1/posts/{id}/co-author', { params: { path: { id } }, body: { nickname } }),
      ),
    accept: (id) =>
      outcome(() => client.POST('/api/v1/posts/{id}/co-author/accept', { params: { path: { id } } })),
    remove: (id) =>
      outcome(() => client.DELETE('/api/v1/posts/{id}/co-author', { params: { path: { id } } })),
  }
}

async function bff(body: Record<string, string>): Promise<CoAuthorOutcome> {
  try {
    const response = await $fetch.raw('/bff/co-author', { method: 'POST', body, ignoreResponseError: true })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function coAuthorApi(): CoAuthorApi {
  return {
    invite: (id, nickname) => bff({ action: 'invite', id, nickname }),
    accept: (id) => bff({ action: 'accept', id }),
    remove: (id) => bff({ action: 'remove', id }),
  }
}

/** The nickname as the API takes it: people also type it as «@boris». */
export const nicknameOf = (typed: string): string => typed.trim().replace(/^@/, '')

/** The person as the page names them: the blog's title, «Пользователь» when the blog cannot be read. */
export const personName = (person: Post['coAuthor'] | undefined): string =>
  person ? blogTitle(person) : t('notifications.someone')

/** The post without its co-author and without an invitation: what it is after `remove`. */
export function withoutCoAuthor(post: Post): Post {
  return { ...post, coAuthorAccountId: null, coAuthor: null, coAuthorInvitation: null }
}

/** Why a call was refused: the words for the person, beside the nickname's field when `field` says so. */
export function coAuthorProblem(result: CoAuthorOutcome): { field: boolean; text: string } {
  const body = result.body as { code?: string; errors?: { nickname?: string[] } } | null | undefined
  const code = body?.code ?? ''
  if (result.status === 400 && body?.errors?.nickname?.[0])
    return { field: true, text: body.errors.nickname[0] }
  if (result.status === 401) return { field: false, text: t('settings.sessionEnded') }
  if (code.endsWith('email_not_confirmed')) return { field: false, text: t('coAuthor.emailNotConfirmed') }
  if (code === 'posts.co_author_unavailable') return { field: true, text: t('coAuthor.unavailable') }
  if (code === 'posts.co_author_taken') return { field: false, text: t('coAuthor.taken') }
  if (code === 'posts.under_review') return { field: false, text: t('coAuthor.underReview') }
  if (code === 'posts.co_author_invitation_not_found') return { field: false, text: t('coAuthor.gone') }
  if (result.status === 429) return { field: false, text: t('coAuthor.tooMany') }
  return { field: false, text: t('coAuthor.failed') }
}

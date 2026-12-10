// The answer to an edit of a channel's post offered to its author (E19-11b, FR-TG-4, ADR-0254, docs/ui/notifications.md):
// the author already edited the post here, so the bridge kept their text and the notification `telegram_post_edit`
// offers the channel's version. «Показать правку канала» reads it (GET /api/v1/posts/{id}/telegram-edit), «Применить»
// makes it the post's new version (POST …/telegram-edit/apply), «Оставить свой текст» dismisses it
// (DELETE …/telegram-edit). The calls need the person's access token, which only the site's server holds (ADR-0018),
// so the browser goes through /bff/telegram-edits/{id} (server/routes/bff/telegram-edits/).
import type { ApiClient } from './client'
import { antispamRefusal } from './antispam'
import { outcome, type RegistrationOutcome } from './registration'
import { restrictedCode } from './restrictions'
import type { PostDocument } from '../editor/document'
import { editText } from '../utils/post-edit'
import { t } from '../i18n'

export type EditOutcome = RegistrationOutcome

export const editActions = ['apply', 'keep'] as const
export type EditAction = (typeof editActions)[number]

/** The channel's version of the post, as the API gives it. */
export interface ChannelEdit {
  title: string | null
  body: PostDocument
  offeredAt: string
}

export interface TelegramEditsApi {
  load(postId: string): Promise<EditOutcome>
  answer(postId: string, action: EditAction): Promise<EditOutcome>
}

/** The API calls with the person's token: the site's server makes them. */
export function ownTelegramEdits(client: ApiClient) {
  const options = (id: string) => ({ params: { path: { id } } })
  return {
    load: (id: string) => outcome(() => client.GET('/api/v1/posts/{id}/telegram-edit', options(id))),
    answer: (id: string, action: EditAction) =>
      action === 'apply'
        ? outcome(() => client.POST('/api/v1/posts/{id}/telegram-edit/apply', options(id)))
        : outcome(() => client.DELETE('/api/v1/posts/{id}/telegram-edit', options(id))),
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function telegramEditsApi(): TelegramEditsApi {
  const path = (postId: string) => `/bff/telegram-edits/${encodeURIComponent(postId)}`
  const call = async (postId: string, init: { method: 'GET' | 'POST'; body?: { action: EditAction } }) => {
    try {
      const response = await $fetch.raw(path(postId), { ...init, ignoreResponseError: true })
      return { status: response.status, body: response._data }
    } catch {
      return { status: 0 }
    }
  }
  return {
    load: (postId) => call(postId, { method: 'GET' }),
    answer: (postId, action) => call(postId, { method: 'POST', body: { action } }),
  }
}

/** The channel's version as plain text: its title, then the text of its blocks (utils/post-edit.ts). */
export function channelText(edit: ChannelEdit): string {
  return editText(edit.title ?? '', edit.body)
}

/** Whether the answer was taken: the edit applied, or dismissed. */
export function isSettled(result: EditOutcome): boolean {
  return result.status >= 200 && result.status < 300
}

/** Whether the offer is no longer there: answered in another tab, or the post deleted. */
export function isGone(result: EditOutcome): boolean {
  return result.status === 404
}

/**
 * Why an answer was not taken, in the person's words: the antispam's own message, the post changed meanwhile, a ban, an
 * unconfirmed email, the session ended or a failure.
 */
export function editError(result: EditOutcome): string {
  const code = ((result.body ?? {}) as { code?: unknown }).code
  if (result.status === 401) return t('settings.sessionEnded')
  if (result.status === 404) return t('telegramEdit.gone')
  if (result.status === 403 && code === 'email_not_confirmed') return t('telegramEdit.emailNotConfirmed')
  if (result.status === 403 && code === restrictedCode) return t('telegramEdit.restricted')
  if (result.status === 409) return t('telegramEdit.conflict')
  return antispamRefusal(result.status, result.body) ?? t('telegramEdit.failed')
}

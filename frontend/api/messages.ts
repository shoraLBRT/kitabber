// The dialogs of the signed-in person (E13-02, FR-MSG, ADR-0202): the list, the latest activity first, page by page with
// a cursor, each row with the other person, the start of the last message and the number of the unread ones; and the
// number of all the unread messages for the counter of «Сообщения» in the menu. The calls need the person's access
// token, which only the site's server holds (ADR-0018), so the browser goes through /bff/dialogs
// (server/routes/bff/dialogs*.ts).
import type { ApiClient } from './client'
import { outcome, type RegistrationOutcome } from './registration'
import type { components } from './schema'
import { t } from '../i18n'

export type DialogsOutcome = RegistrationOutcome

/** One row of the list. */
export type DialogSummary = components['schemas']['DialogSummaryView']

/** A page of the list. */
export type DialogPage = components['schemas']['CursorPageOfDialogSummaryView']

export interface DialogsApi {
  load(cursor?: string | null): Promise<DialogsOutcome>
  unread(): Promise<DialogsOutcome>
}

/** The API calls with the person's token: the site's server makes them (server/routes/bff). */
export function ownDialogs(client: ApiClient) {
  return {
    load: (cursor?: string | null) =>
      outcome(() => client.GET('/api/v1/dialogs', { params: { query: cursor ? { cursor } : {} } })),
    unread: () => outcome(() => client.GET('/api/v1/dialogs/unread')),
  }
}

async function bff(path: string, query: Record<string, string> = {}): Promise<DialogsOutcome> {
  try {
    const response = await $fetch.raw(path, { method: 'GET', ignoreResponseError: true, query })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function dialogsApi(): DialogsApi {
  return {
    load: (cursor) => bff('/bff/dialogs', cursor ? { cursor } : {}),
    unread: () => bff('/bff/dialogs/unread'),
  }
}

/** The number of the unread messages of an answer of `unread`; `null` when the call failed. */
export function unreadMessagesOf(result: DialogsOutcome): number | null {
  const unread = (result.body as { unread?: unknown } | undefined)?.unread
  return result.status === 200 && typeof unread === 'number' ? unread : null
}

/** The other person as a row names them: the blog's name, else its nickname, else «Пользователь». */
export function peerName(dialog: Pick<DialogSummary, 'peer'>): string {
  return dialog.peer.name || (dialog.peer.nickname ? `@${dialog.peer.nickname}` : t('messages.someone'))
}

/** The start of the last message; the person's own one begins with «Вы: ». */
export function previewText(dialog: Pick<DialogSummary, 'peer' | 'lastMessage'>): string {
  const last = dialog.lastMessage
  if (!last) return ''
  return last.senderAccountId === dialog.peer.accountId ? last.text : t('messages.own') + last.text
}

/** The next page after the rows shown: a dialog already shown is not shown twice (it may have moved up meanwhile). */
export function appendDialogs(
  shown: readonly DialogSummary[],
  next: readonly DialogSummary[],
): DialogSummary[] {
  const seen = new Set(shown.map((d) => d.id))
  return [...shown, ...next.filter((d) => !seen.has(d.id))]
}

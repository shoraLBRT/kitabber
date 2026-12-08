// The dialogs of the signed-in person (E13-02, FR-MSG, ADR-0202): the list, the latest activity first, page by page with
// a cursor, each row with the other person, the start of the last message and the number of the unread ones; and the
// number of all the unread messages for the counter of «Сообщения» in the menu. The calls need the person's access
// token, which only the site's server holds (ADR-0018), so the browser goes through /bff/dialogs
// (server/routes/bff/dialogs*.ts). The dialog screen (E13-03, ADR-0203) reads a dialog and its messages, sends with a
// key that makes a repeated send harmless, and marks the dialog read.
import type { ApiClient } from './client'
import type { MediaUpload } from './media'
import { lookUpProfile } from './profiles'
import { outcome, type RegistrationOutcome } from './registration'
import type { components } from './schema'
import { t } from '../i18n'

export type DialogsOutcome = RegistrationOutcome

/** One row of the list. */
export type DialogSummary = components['schemas']['DialogSummaryView']

/** A page of the list. */
export type DialogPage = components['schemas']['CursorPageOfDialogSummaryView']

/** A search of the dialogs is at most this many characters, as the API checks (E13-07). */
export const dialogSearchMaxLength = 50

/** The query of a page of the list: the search by the other person (E13-07) and the cursor; empty values are left out. */
export function dialogsQuery(cursor?: string | null, search = '') {
  const q = search.trim()
  return { ...(q ? { q } : {}), ...(cursor ? { cursor } : {}) }
}

export interface DialogsApi {
  load(cursor?: string | null, search?: string): Promise<DialogsOutcome>
  unread(): Promise<DialogsOutcome>
}

/** The API calls with the person's token: the site's server makes them (server/routes/bff). */
export function ownDialogs(client: ApiClient) {
  return {
    load: (cursor?: string | null, search?: string) =>
      outcome(() => client.GET('/api/v1/dialogs', { params: { query: dialogsQuery(cursor, search) } })),
    unread: () => outcome(() => client.GET('/api/v1/dialogs/unread')),
    with: (accountId: string) =>
      outcome(() => client.GET('/api/v1/dialogs/with/{accountId}', { params: { path: { accountId } } })),
    sendTo: (accountId: string, text: string, clientId: string | null, images: string[]) =>
      outcome(() =>
        client.POST('/api/v1/dialogs/with/{accountId}/messages', {
          params: { path: { accountId } },
          body: { text, clientId, images },
        }),
      ),
    dialog: (id: string) => outcome(() => client.GET('/api/v1/dialogs/{id}', { params: { path: { id } } })),
    messages: (id: string, cursor?: string | null) =>
      outcome(() =>
        client.GET('/api/v1/dialogs/{id}/messages', {
          params: { path: { id }, query: cursor ? { cursor } : {} },
        }),
      ),
    send: (id: string, text: string, clientId: string | null, images: string[]) =>
      outcome(() =>
        client.POST('/api/v1/dialogs/{id}/messages', {
          params: { path: { id } },
          body: { text, clientId, images },
        }),
      ),
    edit: (id: string, messageId: string, text: string) =>
      outcome(() =>
        client.PATCH('/api/v1/dialogs/{id}/messages/{messageId}', {
          params: { path: { id, messageId } },
          body: { text },
        }),
      ),
    remove: (id: string, messageId: string) =>
      outcome(() =>
        client.DELETE('/api/v1/dialogs/{id}/messages/{messageId}', { params: { path: { id, messageId } } }),
      ),
    markRead: (id: string) =>
      outcome(() => client.POST('/api/v1/dialogs/{id}/read', { params: { path: { id } } })),
  }
}

async function bff(
  path: string,
  query: Record<string, string> = {},
  method: 'GET' | 'POST' | 'PATCH' | 'DELETE' = 'GET',
  body?: Record<string, unknown>,
): Promise<DialogsOutcome> {
  try {
    const response = await $fetch.raw(path, { method, ignoreResponseError: true, query, body })
    return { status: response.status, body: response._data }
  } catch {
    return { status: 0 }
  }
}

/** The calls as the browser makes them: through the site's own server, which answers with the API's status. */
export function dialogsApi(): DialogsApi {
  return {
    load: (cursor, search) => bff('/bff/dialogs', dialogsQuery(cursor, search)),
    unread: () => bff('/bff/dialogs/unread'),
  }
}

/** A dialog as its screen shows it: the other person in the header (E13-03). */
export type DialogInfo = components['schemas']['DialogView']

/** The other person of a dialog. */
export type DialogPeer = components['schemas']['DialogPeerView']

/** Where writing to a person begins (#610, ADR-0219): the dialog with them, or only who they are while there is none. */
export interface DialogStart {
  peer: DialogPeer
  dialog: DialogInfo | null
}

/** The start in an answer of `start`; `null` when the call failed. */
export function dialogStartOf(result: DialogsOutcome): DialogStart | null {
  const start = result.body as DialogStart | null | undefined
  return result.status === 200 && start?.peer ? start : null
}

/**
 * Finds whom a blog's address names and the dialog with them, for the site's server. 404 when there is nobody to write to:
 * no such blog, a topic, or the person's own blog. It only reads: a dialog is made by its first message.
 */
export async function startDialog(client: ApiClient, blog: string): Promise<DialogsOutcome> {
  const found = await lookUpProfile(client, blog)
  if (found.status === 'error') return { status: 502 }
  if (found.status === 'not-found' || found.owner || found.profile.type !== 'personal') return { status: 404 }
  const { accountId, id, name, nickname, avatarSources } = found.profile
  if (!accountId) return { status: 404 }
  const existing = await ownDialogs(client).with(accountId)
  if (existing.status === 200) {
    const dialog = existing.body as DialogInfo
    return { status: 200, body: { peer: dialog.peer, dialog } satisfies DialogStart }
  }
  if (existing.status !== 404) return existing
  const peer: DialogPeer = { accountId, blogId: id, name, nickname, avatarSources }
  return { status: 200, body: { peer, dialog: null } satisfies DialogStart }
}

/** A message as the API gives it. */
export type DirectMessage = components['schemas']['MessageView']

/** A page of a dialog's messages, newest first. */
export type MessagePage = components['schemas']['CursorPageOfMessageView']

/** The calls of the dialog screen (E13-03, ADR-0203). */
export interface DialogApi {
  /** Whom a blog's address names and the dialog with them, if there is one (#610, ADR-0219). */
  start(blog: string): Promise<DialogsOutcome>
  /** Sends to a person by their account: the first message makes the dialog. */
  sendTo(accountId: string, text: string, clientId: string, images: string[]): Promise<DialogsOutcome>
  dialog(id: string): Promise<DialogsOutcome>
  messages(id: string, cursor?: string | null): Promise<DialogsOutcome>
  send(id: string, text: string, clientId: string, images: string[]): Promise<DialogsOutcome>
  /** Uploads a picture for a message (E13-04, ADR-0215): private, for the dialog's two participants only. */
  upload(file: File): Promise<MediaUpload>
  markRead(id: string): Promise<DialogsOutcome>
  /** Changes the text of the person's own message (E13-05, ADR-0216). */
  edit(id: string, message: string, text: string): Promise<DialogsOutcome>
  /** Deletes the person's own message for both people. */
  remove(id: string, message: string): Promise<DialogsOutcome>
}

/** The dialog screen's calls as the browser makes them, through /bff/dialogs/{id} (server/routes/bff/dialogs/). */
export function dialogApi(): DialogApi {
  const base = (id: string) => `/bff/dialogs/${encodeURIComponent(id)}`
  return {
    start: (blog) => bff(`/bff/dialogs/with/${encodeURIComponent(blog)}`),
    sendTo: (accountId, text, clientId, images) =>
      bff(`/bff/dialogs/with/${encodeURIComponent(accountId)}/messages`, {}, 'POST', {
        text,
        clientId,
        images,
      }),
    dialog: (id) => bff(base(id)),
    messages: (id, cursor) => bff(`${base(id)}/messages`, cursor ? { cursor } : {}),
    send: (id, text, clientId, images) => bff(`${base(id)}/messages`, {}, 'POST', { text, clientId, images }),
    upload: async (file) => {
      const form = new FormData()
      form.append('file', file, file.name)
      return $fetch<MediaUpload>('/bff/dialogs/images', { method: 'POST', body: form }).catch(() => ({
        status: 'error' as const,
      }))
    },
    markRead: (id) => bff(`${base(id)}/read`, {}, 'POST'),
    edit: (id, message, text) =>
      bff(`${base(id)}/messages/${encodeURIComponent(message)}`, {}, 'PATCH', { text }),
    remove: (id, message) => bff(`${base(id)}/messages/${encodeURIComponent(message)}`, {}, 'DELETE'),
  }
}

/** The longest message, in characters (FR-MSG; DirectMessage.TextMaxLength in the API). */
export const messageMaxLength = 4000

/** The most pictures of a message (DirectMessage.MaxImages in the API, ADR-0215). */
export const maxMessageImages = 4

/** A picture of a message on the screen; `local` is the picked file's object URL while the message is being sent. */
export type ChatImage = components['schemas']['MessageImageView'] & { local?: string }

/** Where the page reads a picture of a dialog: the site's own route, which needs the person's session (ADR-0215). */
export function messageImageUrl(dialogId: string, image: string): string {
  return `/bff/dialogs/${encodeURIComponent(dialogId)}/images/${encodeURIComponent(image)}`
}

/** The bytes of a picture from the API, for the site's server: a file, not a call of the generated client; `null` without an answer. */
export async function fetchMessageImage(
  apiBase: string,
  dialogId: string,
  image: string,
  headers: Record<string, string>,
): Promise<Response | null> {
  try {
    return await fetch(`${apiBase}/api/v1/dialogs/${dialogId}/images/${image}`, { headers })
  } catch {
    return null
  }
}

/** The realtime event of a new message in the own account's topic (ADR-0203); its data is a `DirectMessage`. */
export const messageSentType = 'messages.sent'

/** The realtime event of a changed text in the own account's topic (E13-05, ADR-0216); its data is a `DirectMessage`. */
export const messageEditedType = 'messages.edited'

/** The realtime event of a deleted message (E13-05, ADR-0216): `{ dialogId, id }`. */
export const messageDeletedType = 'messages.deleted'

/** The data of `messages.deleted`. */
export interface DeletedMessage {
  dialogId: string
  id: string
}

/** The realtime event of a dialog read in another tab (ADR-0203): `{ dialogId, unread, dialogs }`. */
export const dialogReadType = 'dialogs.read'

/** The realtime event of the other person having read the dialog (E13-06, ADR-0217): `{ dialogId, readUpTo }`. */
export const messagesReadType = 'messages.read'

/** The data of `messages.read`: the messages sent up to `readUpTo` are read. */
export interface MessagesRead {
  dialogId: string
  readUpTo: string
}

/**
 * The mark of the person's own message the API keeps (E13-06, ADR-0217): «read» once the other person has read up to it.
 * Compared as times, not strings: a message just sent has a finer fraction of a second than the same one read later.
 */
export function deliveryOf(sentAt: string, readUpTo: string | null): 'delivered' | 'read' {
  return readUpTo !== null && Date.parse(sentAt) <= Date.parse(readUpTo) ? 'read' : 'delivered'
}

/** A message on the screen: one the API keeps, or the person's own that is still being sent or failed to send. */
export type ChatMessage = Omit<DirectMessage, 'images'> & {
  images: ChatImage[]
  state?: 'sending' | 'failed' | 'refused'
}

/**
 * Why a message was not let in: by the recipient (E13-08, ADR-0204), or by the antispam (E13-09, ADR-0218). Sending it
 * again changes nothing.
 */
export type SendRefusal = 'blocked' | 'closed' | 'subscriptionsOnly' | 'newDialogs' | 'repeatedText'

const refusals: Record<string, SendRefusal> = {
  'messages.recipient_blocked': 'blocked',
  'messages.recipient_closed': 'closed',
  'messages.recipient_subscriptions_only': 'subscriptionsOnly',
  'messages.new_dialogs_limit': 'newDialogs',
  'messages.repeated_text': 'repeatedText',
}

/** The antispam's refusals (ADR-0218): the person may change the text or write later, so it goes back to the field. */
export function refusedForNow(refusal: SendRefusal): boolean {
  return refusal === 'newDialogs' || refusal === 'repeatedText'
}

/** The problem code of an answer; `null` without one. */
export function problemCode(result: DialogsOutcome): string | null {
  const code = (result.body as { code?: unknown } | null | undefined)?.code
  return typeof code === 'string' ? code : null
}

/** The refusal of a send's or an edit's answer: a 403 with one of the codes above; `null` for anything else. */
export function sendRefusal(result: DialogsOutcome): SendRefusal | null {
  return result.status === 403 ? (refusals[problemCode(result) ?? ''] ?? null) : null
}

/** The message is gone: deleted in another tab, or by a first try whose answer was lost (E13-05, ADR-0216). */
export function messageGone(result: DialogsOutcome): boolean {
  return result.status === 404 && problemCode(result) === 'messages.message_not_found'
}

/** A repeated send whose message was kept by an earlier try and deleted since (E13-05): it does not come back. */
export function sendDeleted(result: DialogsOutcome): boolean {
  return result.status === 410
}

/** The person's own message before the API answers: shown at once, keyed by the page's key for it. */
export function pendingMessage(
  dialogId: string,
  text: string,
  clientId: string,
  now: Date,
  images: ChatImage[] = [],
): ChatMessage {
  return {
    id: `pending:${clientId}`,
    dialogId,
    senderAccountId: '',
    text,
    sentAt: now.toISOString(),
    clientId,
    images,
    editedAt: null,
    editableUntil: now.toISOString(),
    state: 'sending',
  }
}

/**
 * The version changed last (E13-05, ADR-0216): an event and a page read earlier may come in any order. The API gives every
 * change a later time than the one before, always in one format, so the strings compare as the times do.
 */
export function laterVersion<T extends DirectMessage>(known: T | undefined, incoming: T): T {
  return known && (known.editedAt ?? '') > (incoming.editedAt ?? '') ? known : incoming
}

/**
 * The messages shown with `incoming` ones added: oldest first, each once — a message that came both by the API's
 * answer and by the realtime event, or a page read again after a reconnect, is shown once, and a pending message is
 * replaced by the kept one with its key. Of two versions the one changed last stays. Pending messages stay at the end, in the order they were written.
 */
export function mergeMessages(
  shown: readonly ChatMessage[],
  incoming: readonly DirectMessage[],
): ChatMessage[] {
  const known = new Map(shown.map((m) => [m.id, m]))
  const ids = new Set(incoming.map((m) => m.id))
  const keys = new Set(incoming.flatMap((m) => (m.clientId ? [m.clientId] : [])))
  const kept = shown.filter((m) => !ids.has(m.id) && !(m.state && m.clientId && keys.has(m.clientId)))
  const confirmed = [
    ...kept.filter((m) => !m.state),
    ...incoming.map((m) => laterVersion<ChatMessage>(known.get(m.id), m)),
  ].sort((a, b) => a.sentAt.localeCompare(b.sentAt) || a.id.localeCompare(b.id))
  return [...confirmed, ...kept.filter((m) => m.state)]
}

/** An answer worth sending again with the same key: no answer (the network), a timeout, a throttle or a server error. */
export function retryableSend(status: number): boolean {
  return status === 0 || status === 408 || status === 429 || status >= 500
}

/** The waits before each new try of a send whose answer was lost: about fifteen seconds in all. */
export const sendRetryDelays = [1_000, 2_000, 4_000, 8_000]

/**
 * Sends a message, and sends it again with the same key while the answer is lost (ADR-0203): the API keeps it once
 * however many tries reach it. Gives the last answer: the kept message, the API's refusal, or the last failure.
 */
export async function sendWithRetry(
  call: () => Promise<DialogsOutcome>,
  wait: (ms: number) => Promise<void> = (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
  delays: readonly number[] = sendRetryDelays,
): Promise<DialogsOutcome> {
  let result = await call()
  for (const delay of delays) {
    if (!retryableSend(result.status)) return result
    await wait(delay)
    result = await call()
  }
  return result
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

/**
 * The start of the last message, or «Фото» for pictures without text; the person's own one begins with «Вы: ». «Сообщений
 * нет» once every message of the dialog was deleted (E13-05).
 */
export function previewText(dialog: Pick<DialogSummary, 'peer' | 'lastMessage'>): string {
  const last = dialog.lastMessage
  if (!last) return t('messages.noMessages')
  const text = last.text || (last.images > 0 ? t('messages.photos', { count: last.images }) : '')
  return last.senderAccountId === dialog.peer.accountId ? text : t('messages.own') + text
}

/** The next page after the rows shown: a dialog already shown is not shown twice (it may have moved up meanwhile). */
export function appendDialogs(
  shown: readonly DialogSummary[],
  next: readonly DialogSummary[],
): DialogSummary[] {
  const seen = new Set(shown.map((d) => d.id))
  return [...shown, ...next.filter((d) => !seen.has(d.id))]
}

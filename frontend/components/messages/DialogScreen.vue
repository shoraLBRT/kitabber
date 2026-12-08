<script setup lang="ts">
// The screen of one dialog (E13-03, FR-MSG, ADR-0203) at /messages/{id}: the other person in the header, the messages
// oldest first with «Показать раньше» for the earlier pages, and the field to write. Messages come without a reload:
// the own account's topic brings `messages.sent` for this dialog, and the screen adds it once (the API's answer and
// the event may both bring the same message). A message from the other person marks the dialog read. After a break of
// the channel the newest page is read again, so nothing said meanwhile is lost.
//
// Sending: the message shows at once as «Отправляется» with a key made for it; when the answer is lost (no network, a
// server error) it is sent again with the same key, and the API keeps it once. When every try failed it stays as «Не
// отправлено» with «Отправить ещё раз», which sends it again with the same key. A message the recipient does not let in
// (E13-08, ADR-0204: they blocked the person or narrowed who may write) is not retried: it stays «Не отправлено» with no
// button, and a notice above the field says why. What the antispam refused (E13-09, ADR-0218) goes back to the field with
// its pictures, to be changed or sent later, unless the person is already writing the next message. Up to four pictures go with a message, or without any text (E13-04,
// ADR-0215): each is uploaded as soon as it is picked and waits under the field with «Убрать фото».
//
// A message's «…» or a long press on it (E13-05, ADR-0216): copy its text, change or delete the own one. A change and a
// deletion come to both people by `messages.edited` and `messages.deleted`; what is deleted stays off the screen whatever
// answer comes later. After a break of the channel every page shown is read again: a message missing from it was deleted
// meanwhile.
//
// The person's own message says «доставлено» once the API keeps it and «прочитано» once the other person has read up to it
// (E13-06, ADR-0217): the dialog brings how far they have, `messages.read` moves it, and so does their answer. For the same
// reason a dialog open in a hidden tab is not read: it is marked when the tab is looked at.
//
// Opened by the other person's blog instead of a dialog (#610, ADR-0219, /messages/with/{blog}), the screen shows the dialog
// of the two, or an empty one that exists only here until a message is kept: the first own one, sent to the account, or one
// the other person sends meanwhile. Then `opened` gives the page the dialog's id, and the screen goes on as it is, with what
// is typed and being sent. States: a skeleton while loading,
// «Сообщений пока нет», a failure with «Повторить», a dialog that is not the person's. The calls and the channel come
// in as props, so the screen is tested without a server.
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue'
import MessageEdit from './MessageEdit.vue'
import MessageImages from './MessageImages.vue'
import MessageMenu from './MessageMenu.vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiModal from '../ui/UiModal.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import {
  deliveryOf,
  dialogReadType,
  dialogStartOf,
  laterVersion,
  maxMessageImages,
  mergeMessages,
  messageDeletedType,
  messageEditedType,
  messageGone,
  messageMaxLength,
  messageSentType,
  messagesReadType,
  peerName,
  pendingMessage,
  problemCode,
  refusedForNow,
  sendDeleted,
  sendRefusal,
  sendWithRetry,
  unreadMessagesOf,
  type ChatImage,
  type ChatMessage,
  type DeletedMessage,
  type DialogApi,
  type DialogInfo,
  type DialogPeer,
  type DirectMessage,
  type MessagePage,
  type MessagesRead,
  type SendRefusal,
} from '../../api/messages'
import type { RealtimeChannel } from '../../realtime/channel'
import { useLongPress } from '../../composables/useLongPress'
import { phoneQuery, useMediaQuery } from '../../composables/useMediaQuery'
import { useToast } from '../../composables/useToast'
import { copyText } from '../../utils/clipboard'
import { uploadMessage } from '../../utils/comment-attachments'
import { keepFocus } from '../../utils/focus'
import { messageMenuItems, type MessageMenuAction } from '../../utils/message-menu'
import { locale, t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    api: DialogApi
    /** The dialog; without it `blog` says whom to write to. */
    dialogId?: string | null
    /** The other person's blog: its nickname or id, as in its address. */
    blog?: string | null
    channel?: Pick<RealtimeChannel, 'on' | 'onReconnect'> | null
    wait?: (ms: number) => Promise<void>
    newKey?: () => string
  }>(),
  { dialogId: null, blog: null, channel: null, wait: undefined, newKey: () => crypto.randomUUID() },
)

const emit = defineEmits<{ read: [unread: number]; opened: [dialogId: string] }>()

/** The dialog on the screen; `null` while there is none with this person yet. */
const id = ref(props.dialogId)

const state = ref<'loading' | 'error' | 'missing' | 'ready'>('loading')
const peer = ref<DialogPeer | null>(null)
const messages = ref<ChatMessage[]>([])
const cursor = ref<string | null>(null)
const loadingOlder = ref(false)
const olderFailed = ref(false)
const text = ref('')
const refusal = ref<SendRefusal | null>(null)
const refusalText: Record<SendRefusal, string> = {
  blocked: t('messages.dialog.refusedBlocked'),
  closed: t('messages.dialog.refusedClosed'),
  subscriptionsOnly: t('messages.dialog.refusedSubscriptionsOnly'),
  newDialogs: t('messages.dialog.refusedNewDialogs'),
  repeatedText: t('messages.dialog.refusedRepeatedText'),
}
const tooLong = computed(() => text.value.trim().length > messageMaxLength)
const end = ref<HTMLElement | null>(null)
const field = ref<HTMLTextAreaElement | null>(null)
const form = ref<HTMLFormElement | null>(null)
const fileInput = ref<HTMLInputElement | null>(null)
const fieldId = `dialog-text-${props.dialogId ?? props.blog}`

/** A picked picture: being uploaded, uploaded (`image`), or failed with the reason. */
interface Draft {
  key: number
  local: string
  status: 'uploading' | 'ready' | 'error'
  image?: ChatImage
  message?: string
}

const drafts = ref<Draft[]>([])
const ready = computed(() => drafts.value.flatMap((draft) => (draft.image ? [draft.image] : [])))
const full = computed(() => drafts.value.length >= maxMessageImages)
const sendable = computed(
  () =>
    (text.value.trim() !== '' || ready.value.length > 0) &&
    !tooLong.value &&
    !drafts.value.some((draft) => draft.status === 'uploading'),
)
let picked = 0
// The object URLs of the picked files: the bubble of a message being sent shows them, so they live as long as the screen.
const objectUrls: string[] = []

async function attach(file: File) {
  const local = typeof URL.createObjectURL === 'function' ? URL.createObjectURL(file) : ''
  if (local) objectUrls.push(local)
  const key = ++picked
  drafts.value = [...drafts.value, { key, local, status: 'uploading' }]
  const outcome = await props.api.upload(file)
  const done: Partial<Draft> =
    outcome.status === 'uploaded'
      ? {
          status: 'ready',
          image: {
            id: outcome.media.id,
            width: outcome.media.width ?? 1,
            height: outcome.media.height ?? 1,
            available: true,
            preview: outcome.media.preview,
            local: local || undefined,
          },
        }
      : { status: 'error', message: uploadMessage('image', outcome.status) }
  drafts.value = drafts.value.map((draft) => (draft.key === key ? { ...draft, ...done } : draft))
}

function onPicked(event: Event) {
  const input = event.target as HTMLInputElement
  const files = [...(input.files ?? [])]
  input.value = ''
  for (const file of files.slice(0, maxMessageImages - drafts.value.length)) void attach(file)
}

function detach(draft: Draft) {
  drafts.value = drafts.value.filter((item) => item.key !== draft.key)
  void keepFocus(form.value, '.dialog__attach')
}

const timeFormat = new Intl.DateTimeFormat(locale, {
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
})

const timeOf = (at: string) => timeFormat.format(new Date(at))

function pageOf(body: unknown): MessagePage | null {
  const page = body as MessagePage | undefined
  return Array.isArray(page?.items) ? page : null
}

const root = ref<HTMLElement | null>(null)
const toast = useToast()
// What is deleted never comes back, and a change is not undone, by an answer that was on its way meanwhile.
const gone = new Set<string>()
const edits = new Map<string, DirectMessage>()

function add(incoming: readonly DirectMessage[]) {
  const latest = incoming.map((m) => laterVersion(edits.get(m.id), m))
  messages.value = mergeMessages(messages.value, latest).filter((m) => !gone.has(m.id))
}

function own(message: ChatMessage): boolean {
  return message.state !== undefined || message.senderAccountId !== peer.value?.accountId
}

async function toEnd() {
  await nextTick()
  end.value?.scrollIntoView?.({ block: 'end' })
}

/** The other person has read the messages sent up to this moment; an answer or an event that came late takes nothing back. */
const peerReadUpTo = ref<string | null>(null)

function readByPeer(at: string | null) {
  if (at && (!peerReadUpTo.value || Date.parse(at) > Date.parse(peerReadUpTo.value))) peerReadUpTo.value = at
}

// The other person sees the mark, so it is set only while the page is looked at; a hidden one sets it when it is shown.
let unmarked = false

async function markRead() {
  unmarked = document.visibilityState === 'hidden'
  if (unmarked || !id.value) return
  const unread = unreadMessagesOf(await props.api.markRead(id.value))
  if (unread !== null) emit('read', unread)
}

/** Looks for the dialog with the blog's owner; `false` when there is nothing to load: no dialog yet, or no such person. */
async function find(): Promise<boolean> {
  const result = await props.api.start(props.blog ?? '')
  const start = dialogStartOf(result)
  if (!start) {
    state.value = result.status === 404 ? 'missing' : 'error'
    return false
  }
  peer.value = start.peer
  if (start.dialog) {
    id.value = start.dialog.id
    emit('opened', start.dialog.id)
    return true
  }
  state.value = 'ready'
  await nextTick()
  // The person came to write; a focus they have moved meanwhile stays.
  const active = document.activeElement
  if (!active || active === document.body || active.id === 'content') field.value?.focus()
  return false
}

/** The empty dialog of this screen exists now: the page gets its address, the screen what was said in it already. */
function adopt(dialogId: string) {
  if (id.value) return
  id.value = dialogId
  emit('opened', dialogId)
  void catchUp()
}

async function load() {
  state.value = 'loading'
  if (!id.value && !(await find())) return
  const [info, page] = await Promise.all([props.api.dialog(id.value!), props.api.messages(id.value!)])
  if (info.status === 404) {
    state.value = 'missing'
    return
  }
  const items = page.status === 200 ? pageOf(page.body) : null
  if (info.status !== 200 || !items) {
    state.value = 'error'
    return
  }
  const dialog = info.body as DialogInfo
  peer.value = dialog.peer
  readByPeer(dialog.peerReadUpTo)
  messages.value = messages.value.filter((m) => m.state)
  add(items.items)
  cursor.value = items.nextCursor ?? null
  olderFailed.value = false
  state.value = 'ready'
  await toEnd()
  await markRead()
}

async function loadOlder() {
  if (!id.value || !cursor.value || loadingOlder.value) return
  loadingOlder.value = true
  const result = await props.api.messages(id.value, cursor.value)
  loadingOlder.value = false
  const page = result.status === 200 ? pageOf(result.body) : null
  if (!page) {
    olderFailed.value = true
    return
  }
  olderFailed.value = false
  add(page.items)
  cursor.value = page.nextCursor ?? null
}

// After a break the events said meanwhile are lost: the pages are read again back to the oldest message shown. One shown
// before the reading and missing from it was deleted meanwhile.
async function catchUp() {
  if (state.value !== 'ready') return
  const dialogId = id.value
  if (!dialogId) {
    const made = dialogStartOf(await props.api.start(props.blog ?? ''))?.dialog
    if (made) adopt(made.id)
    return
  }
  void props.api.dialog(dialogId).then((info) => {
    if (info.status === 200) readByPeer((info.body as DialogInfo).peerReadUpTo)
  })
  const before = messages.value.filter((m) => !m.state)
  const oldest = before[0] ? Date.parse(before[0].sentAt) : Infinity
  const fresh: DirectMessage[] = []
  let next: string | null = null
  let whole = true
  do {
    const result = await props.api.messages(dialogId, next)
    const page = result.status === 200 ? pageOf(result.body) : null
    if (!page) {
      whole = false
      break
    }
    fresh.push(...page.items)
    next = page.nextCursor ?? null
  } while (next && Date.parse(fresh.at(-1)?.sentAt ?? '') >= oldest)
  if (whole) {
    const kept = new Set(fresh.map((m) => m.id))
    for (const message of before) if (!kept.has(message.id)) forget(message.id)
    cursor.value = next
  }
  const known = new Set(messages.value.map((m) => m.id))
  const last = messages.value.findLast((m) => !m.state)
  add(fresh)
  if (fresh.some((m) => !known.has(m.id) && !gone.has(m.id) && (!last || m.sentAt > last.sentAt))) {
    await toEnd()
    await markRead()
  }
}

function change(message: DirectMessage) {
  if (message.dialogId !== id.value) return
  edits.set(message.id, laterVersion(edits.get(message.id), message))
  // One of an earlier page that is not read yet comes with that page.
  if (messages.value.some((m) => m.id === message.id)) add([message])
}

// Takes a deleted message off the screen. The focus it held goes to the message next to it, else to the field.
function forget(id: string) {
  gone.add(id)
  edits.delete(id)
  const index = messages.value.findIndex((m) => m.id === id)
  if (index < 0) return
  const held =
    confirming.value === id ||
    sheetFor.value === id ||
    root.value?.querySelector(`[data-id="${id}"]`)?.contains(document.activeElement)
  messages.value = messages.value.filter((m) => m.id !== id)
  if (confirming.value === id) confirming.value = null
  if (sheetFor.value === id) sheetFor.value = null
  if (editing.value === id) editing.value = null
  const near = messages.value[index] ?? messages.value[index - 1]
  if (held) void focusMenu(near?.id)
}

async function focusMenu(id: string | undefined) {
  if (id) await keepFocus(root.value, `[data-id="${id}"] .message-menu button`)
  await keepFocus(root.value, '.dialog__field')
}

/** The message whose sheet is open, whose text is being changed, and whose deletion is being confirmed. */
const sheetFor = ref<string | null>(null)
const editing = ref<string | null>(null)
const confirming = ref<string | null>(null)
const removing = ref(false)
const isPhone = useMediaQuery(phoneQuery)
const press = useLongPress<ChatMessage>((message) => {
  if (!isPhone.value || editing.value === message.id) return
  if (messageMenuItems(message, own(message), Date.now()).length > 0) sheetFor.value = message.id
})

async function act(message: ChatMessage, action: MessageMenuAction) {
  if (action === 'edit') editing.value = message.id
  else if (action === 'delete') confirming.value = message.id
  else if (await copyText(message.text)) toast.show(t('messages.actions.copied'), { tone: 'success' })
  else toast.show(t('messages.actions.copyFailed'), { tone: 'error' })
}

/** Saves the new text; gives the reason when it was not taken. */
async function saveEdit(message: ChatMessage, value: string): Promise<string | null> {
  const result = await props.api.edit(message.dialogId, message.id, value)
  if (result.status === 200) {
    change(result.body as DirectMessage)
    return null
  }
  if (messageGone(result)) {
    forget(message.id)
    toast.show(t('messages.actions.alreadyDeleted'), { tone: 'error' })
    return null
  }
  const refused = sendRefusal(result)
  if (refused) return refusalText[refused]
  return problemCode(result) === 'messages.edit_closed'
    ? t('messages.actions.editClosed')
    : t('messages.actions.editFailed')
}

function closeEdit(id: string) {
  if (editing.value !== id) return
  editing.value = null
  void focusMenu(id)
}

async function confirmRemove() {
  const message = confirming.value
  if (!id.value || !message || removing.value) return
  removing.value = true
  try {
    const result = await props.api.remove(id.value, message)
    // Already gone: another tab deleted it, or an earlier try whose answer was lost.
    if (result.status === 204 || messageGone(result)) {
      forget(message)
      toast.show(t('messages.actions.deleted'))
    } else toast.show(t('messages.actions.deleteFailed'), { tone: 'error' })
  } finally {
    removing.value = false
  }
}

async function receive(message: DirectMessage) {
  if (state.value !== 'ready') return
  const byPeer = message.senderAccountId === peer.value?.accountId
  // The message that makes the dialog: the other person's, or the own one whose event is ahead of its answer.
  if (!id.value && (byPeer || messages.value.some((m) => m.state && m.clientId === message.clientId)))
    adopt(message.dialogId)
  if (message.dialogId !== id.value) return
  const known = messages.value.some((m) => m.id === message.id)
  add([message])
  // Who answers has read what was before (ADR-0202).
  if (byPeer) readByPeer(message.sentAt)
  if (known || gone.has(message.id)) return
  await toEnd()
  if (byPeer) await markRead()
}

async function deliver(pending: ChatMessage) {
  const key = pending.clientId!
  const images = pending.images.map((image) => image.id)
  const result = await sendWithRetry(
    () =>
      id.value
        ? props.api.send(id.value, pending.text, key, images)
        : props.api.sendTo(peer.value!.accountId, pending.text, key, images),
    props.wait,
  )
  if (result.status === 200 || result.status === 201) {
    refusal.value = null
    const kept = result.body as DirectMessage
    adopt(kept.dialogId)
    add([kept])
    return
  }
  if (sendDeleted(result)) {
    messages.value = messages.value.filter((m) => !(m.state && m.clientId === key))
    return
  }
  const refused = sendRefusal(result)
  if (refused) refusal.value = refused
  if (refused && refusedForNow(refused) && text.value.trim() === '' && drafts.value.length === 0) {
    messages.value = messages.value.filter((m) => !(m.state && m.clientId === key))
    text.value = pending.text
    drafts.value = pending.images.map((image) => ({
      key: ++picked,
      local: image.local ?? '',
      status: 'ready',
      image,
    }))
    return
  }
  messages.value = messages.value.map((m) =>
    m.clientId === key && m.state ? { ...m, state: refused ? 'refused' : 'failed' } : m,
  )
}

async function submit() {
  const value = text.value.trim()
  if (!sendable.value) return
  const pending = pendingMessage(id.value ?? '', value, props.newKey(), new Date(), ready.value)
  messages.value = [...messages.value, pending]
  text.value = ''
  drafts.value = []
  // «Отправить» is disabled over the empty field; the person goes on writing.
  field.value?.focus()
  await toEnd()
  await deliver(pending)
}

async function resend(message: ChatMessage) {
  const sending = { ...message, state: 'sending' as const }
  messages.value = messages.value.map((m) => (m.id === message.id ? sending : m))
  field.value?.focus()
  await deliver(sending)
}

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Enter' && !event.shiftKey && !event.isComposing) {
    event.preventDefault()
    void submit()
  }
}

function onVisibility() {
  if (unmarked) void markRead()
}

let stop: (() => void) | null = null
onMounted(() => {
  document.addEventListener('visibilitychange', onVisibility)
  if (props.channel) {
    const offEvent = props.channel.on((event) => {
      if (!event.topic.startsWith('account:')) return
      if (event.type === messageSentType) void receive(event.data as DirectMessage)
      else if (event.type === messageEditedType) change(event.data as DirectMessage)
      else if (event.type === messageDeletedType) {
        const deleted = event.data as DeletedMessage
        if (deleted.dialogId === id.value) forget(deleted.id)
      } else if (event.type === messagesReadType) {
        const read = event.data as MessagesRead
        if (read.dialogId === id.value) readByPeer(read.readUpTo)
      } else if (event.type === dialogReadType) {
        const unread = (event.data as { unread?: unknown } | null)?.unread
        if (typeof unread === 'number') emit('read', unread)
      }
    })
    const offReconnect = props.channel.onReconnect(() => void catchUp())
    stop = () => {
      offEvent()
      offReconnect()
    }
  }
  void load()
})
onBeforeUnmount(() => {
  stop?.()
  document.removeEventListener('visibilitychange', onVisibility)
  for (const url of objectUrls) URL.revokeObjectURL(url)
})

const name = computed(() => (peer.value ? peerName({ peer: peer.value }) : ''))
// An empty dialog leads back to the blog it was opened from; a dialog, and a blog that is not there, to the list.
const back = computed(() =>
  props.blog && !id.value && state.value !== 'missing'
    ? { to: `/u/${props.blog}`, label: t('messages.dialog.backToBlog') }
    : { to: '/messages', label: t('messages.dialog.back') },
)
const hasOlder = computed(() => cursor.value !== null)
</script>

<template>
  <div ref="root" class="dialog" data-testid="dialog-screen" :aria-busy="state === 'loading'">
    <header class="dialog__header">
      <NuxtLink :to="back.to" class="dialog__back" data-testid="dialog-back">
        <span aria-hidden="true">←</span>
        <span class="visually-hidden">{{ back.label }}</span>
      </NuxtLink>
      <template v-if="peer">
        <UiAvatar :name="name" :sources="peer.avatarSources" size="sm" decorative />
        <h1 class="dialog__name" data-testid="dialog-peer">{{ name }}</h1>
      </template>
      <h1 v-else class="dialog__name">{{ t('messages.dialog.title') }}</h1>
    </header>

    <div v-if="state === 'loading'" class="dialog__messages" data-testid="dialog-loading">
      <span class="visually-hidden" role="status">{{ t('messages.dialog.loading') }}</span>
      <UiSkeleton v-for="n in 4" :key="n" size="lg" :width="n % 2 ? '60%' : '45%'" />
    </div>

    <UiState v-else-if="state === 'missing'" tone="not-found" data-testid="dialog-missing">
      {{ blog && !id ? t('messages.dialog.personMissing') : t('messages.dialog.missing') }}
    </UiState>

    <UiState v-else-if="state === 'error'" tone="error" data-testid="dialog-error">
      {{ t('messages.dialog.failed') }}
      <template #actions>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </template>
    </UiState>

    <template v-else>
      <div v-if="hasOlder || olderFailed" class="dialog__older">
        <p v-if="olderFailed" class="dialog__error" role="alert">{{ t('messages.dialog.olderFailed') }}</p>
        <UiButton
          variant="ghost"
          size="sm"
          :loading="loadingOlder"
          data-testid="dialog-older"
          @click="loadOlder()"
        >
          {{ olderFailed ? t('common.retry') : t('messages.dialog.older') }}
        </UiButton>
      </div>
      <UiState v-if="messages.length === 0" data-testid="dialog-empty">
        {{ t('messages.dialog.empty') }}
      </UiState>
      <!-- The live region is around the list: role="log" on the <ol> itself would leave its items without a list. -->
      <div v-else role="log" :aria-label="t('messages.dialog.log')">
        <ol class="dialog__messages" data-testid="dialog-messages">
          <li
            v-for="message in messages"
            :key="message.id"
            :class="[
              'dialog__message',
              {
                'dialog__message--own': own(message),
                'dialog__message--editing': editing === message.id,
              },
            ]"
            :data-id="message.id"
            data-testid="dialog-message"
            :data-state="message.state ?? 'sent'"
            :data-own="own(message)"
            @pointerdown="press.down($event, message)"
            @pointermove="press.move"
            @pointerup="press.end"
            @pointercancel="press.end"
            @contextmenu="press.contextmenu"
          >
            <MessageImages
              v-if="message.images.length > 0"
              :dialog-id="message.dialogId"
              :images="message.images"
            />
            <MessageEdit
              v-if="editing === message.id"
              :message="message"
              :save="(value) => saveEdit(message, value)"
              @close="closeEdit(message.id)"
            />
            <p v-else-if="message.text" class="dialog__text" dir="auto" data-testid="dialog-message-text">
              {{ message.text }}
            </p>
            <span class="dialog__meta">
              <template v-if="message.state === 'sending'">{{ t('messages.dialog.sending') }}</template>
              <span v-else-if="message.state === 'refused'" class="dialog__failed">
                {{ t('messages.dialog.notSent') }}
              </span>
              <template v-else-if="message.state === 'failed'">
                <span class="dialog__failed" role="alert">{{ t('messages.dialog.notSent') }}</span>
                <UiButton variant="ghost" size="sm" data-testid="dialog-resend" @click="resend(message)">
                  {{ t('messages.dialog.resend') }}
                </UiButton>
              </template>
              <time v-else :datetime="message.sentAt">{{ timeOf(message.sentAt) }}</time>
              <span
                v-if="message.editedAt"
                :title="t('messages.actions.editedAt', { time: timeOf(message.editedAt) })"
                data-testid="dialog-message-edited"
                >{{ t('messages.actions.edited') }}</span
              >
              <!-- Not announced: reading a dialog changes the mark of many messages of the log at once. -->
              <span
                v-if="own(message) && !message.state"
                aria-live="off"
                :data-status="deliveryOf(message.sentAt, peerReadUpTo)"
                data-testid="dialog-message-status"
                >{{ t(`messages.dialog.${deliveryOf(message.sentAt, peerReadUpTo)}`) }}</span
              >
              <MessageMenu
                v-if="editing !== message.id"
                :message="message"
                :own="own(message)"
                :time="timeOf(message.sentAt)"
                :sheet="sheetFor === message.id"
                @update:sheet="sheetFor = $event ? message.id : null"
                @select="act(message, $event)"
              />
            </span>
          </li>
        </ol>
      </div>
      <div ref="end" aria-hidden="true" />
      <UiModal
        :open="confirming !== null"
        :title="t('messages.actions.deleteConfirm')"
        @update:open="confirming = null"
      >
        <p class="dialog__confirm">{{ t('messages.actions.deleteConfirmText') }}</p>
        <template #footer>
          <UiButton variant="secondary" data-autofocus @click="confirming = null">
            {{ t('actions.cancel') }}
          </UiButton>
          <UiButton
            variant="danger"
            :loading="removing"
            data-testid="message-delete-confirm"
            @click="confirmRemove()"
          >
            {{ t('actions.delete') }}
          </UiButton>
        </template>
      </UiModal>

      <p v-if="refusal" class="dialog__error" role="alert" data-testid="dialog-refused">
        {{ refusalText[refusal] }}
      </p>
      <form ref="form" class="dialog__composer" data-testid="dialog-composer" @submit.prevent="submit()">
        <label :for="fieldId" class="visually-hidden">{{ t('messages.dialog.text') }}</label>
        <textarea
          :id="fieldId"
          ref="field"
          v-model="text"
          class="dialog__field"
          dir="auto"
          rows="2"
          :placeholder="t('messages.dialog.placeholder')"
          :aria-invalid="tooLong ? 'true' : undefined"
          :aria-describedby="tooLong ? `${fieldId}-error` : undefined"
          data-testid="dialog-text"
          @keydown="onKeydown"
        />
        <p v-if="tooLong" :id="`${fieldId}-error`" class="dialog__error" role="alert">
          {{ t('messages.dialog.tooLong', { max: messageMaxLength }) }}
        </p>
        <ul
          v-if="drafts.length > 0"
          class="dialog__drafts"
          :aria-label="t('messages.dialog.attachments')"
          data-testid="dialog-attachments"
        >
          <li
            v-for="(draft, index) in drafts"
            :key="draft.key"
            class="dialog__draft"
            :data-state="draft.status"
            data-testid="dialog-attachment"
          >
            <img v-if="draft.local" :src="draft.local" alt="" class="dialog__thumb" />
            <span>{{ t('messages.dialog.attachment', { number: index + 1 }) }}</span>
            <span v-if="draft.status === 'uploading'" class="dialog__draft-note" role="status">
              {{ t('messages.dialog.attachmentUploading') }}
            </span>
            <span v-else-if="draft.status === 'error'" class="dialog__error" role="alert">
              {{ draft.message }}
            </span>
            <button
              type="button"
              class="dialog__remove"
              :aria-label="t('messages.dialog.attachmentRemove', { number: index + 1 })"
              data-testid="dialog-attachment-remove"
              @click="detach(draft)"
            >
              ×
            </button>
          </li>
        </ul>
        <div class="dialog__actions">
          <input
            ref="fileInput"
            type="file"
            accept="image/*"
            multiple
            hidden
            data-testid="dialog-attach-input"
            @change="onPicked"
          />
          <UiButton
            class="dialog__attach"
            variant="ghost"
            :disabled="full"
            :title="full ? t('messages.dialog.attachLimit', { max: maxMessageImages }) : undefined"
            data-testid="dialog-attach"
            @click="fileInput?.click()"
          >
            {{ t('messages.dialog.attach') }}
          </UiButton>
          <UiButton type="submit" :disabled="!sendable" data-testid="dialog-send">
            {{ t('messages.dialog.send') }}
          </UiButton>
        </div>
      </form>
    </template>
  </div>
</template>

<style scoped>
.dialog {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.dialog__header {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  padding: 0 var(--space-5);
}

.dialog__back {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  color: inherit;
  font-size: var(--font-size-lg);
  text-decoration: none;
}

.dialog__back:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
}

.dialog__name {
  flex: 1;
  min-width: 0;
  margin: 0;
  overflow: hidden;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.dialog__older {
  display: flex;
  flex-direction: column;
  align-items: center;
  gap: var(--space-2);
}

.dialog__messages {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0 var(--space-5);
  list-style: none;
}

.dialog__message {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  align-self: flex-start;
  box-sizing: border-box;
  max-width: 80%;
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-lg);
  background: var(--color-surface-subtle);
}

.dialog__message--own {
  align-self: flex-end;
  border: var(--size-border) solid var(--color-border-strong);
  background: var(--color-surface);
}

.dialog__message--editing {
  align-self: stretch;
  max-width: none;
}

/* A long press on a phone opens the message's menu, where «Скопировать текст» is, instead of selecting the text. */
@media (max-width: 639px) {
  .dialog__message:not(.dialog__message--editing) {
    user-select: none;
    -webkit-touch-callout: none;
  }
}

.dialog__confirm,
.dialog__text {
  margin: 0;
  overflow-wrap: anywhere;
  white-space: pre-wrap;
}

.dialog__meta {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-xs);
}

.dialog__failed,
.dialog__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.dialog__composer {
  display: flex;
  flex-direction: column;
  align-items: flex-end;
  gap: var(--space-2);
  padding: 0 var(--space-5);
}

.dialog__actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: space-between;
  gap: var(--space-2);
  width: 100%;
}

.dialog__drafts {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  width: 100%;
  margin: 0;
  padding: 0;
  list-style: none;
}

.dialog__draft {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-width: 0;
  font-size: var(--font-size-sm);
}

.dialog__thumb {
  flex: none;
  width: var(--size-touch);
  height: var(--size-touch);
  border-radius: var(--radius-sm);
  object-fit: cover;
}

.dialog__draft-note {
  color: var(--color-muted);
}

.dialog__remove {
  flex: none;
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  margin-left: auto;
  border: none;
  background: none;
  color: var(--color-muted);
  font: inherit;
  cursor: pointer;
}

.dialog__remove:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
}

.dialog__field {
  box-sizing: border-box;
  width: 100%;
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: inherit;
  font: inherit;
  resize: vertical;
}

.dialog__field:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}
</style>

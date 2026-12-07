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
// button, and a notice above the field says why. Up to four pictures go with a message, or without any text (E13-04,
// ADR-0215): each is uploaded as soon as it is picked and waits under the field with «Убрать фото». States: a skeleton while loading,
// «Сообщений пока нет», a failure with «Повторить», a dialog that is not the person's. The calls and the channel come
// in as props, so the screen is tested without a server.
import { computed, nextTick, onBeforeUnmount, onMounted, ref } from 'vue'
import MessageImages from './MessageImages.vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import {
  dialogReadType,
  maxMessageImages,
  mergeMessages,
  messageMaxLength,
  messageSentType,
  peerName,
  pendingMessage,
  sendRefusal,
  sendWithRetry,
  unreadMessagesOf,
  type ChatImage,
  type ChatMessage,
  type DialogApi,
  type DialogInfo,
  type DirectMessage,
  type MessagePage,
  type SendRefusal,
} from '../../api/messages'
import type { RealtimeChannel } from '../../realtime/channel'
import { uploadMessage } from '../../utils/comment-attachments'
import { keepFocus } from '../../utils/focus'
import { locale, t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    api: DialogApi
    dialogId: string
    channel?: Pick<RealtimeChannel, 'on' | 'onReconnect'> | null
    wait?: (ms: number) => Promise<void>
    newKey?: () => string
  }>(),
  { channel: null, wait: undefined, newKey: () => crypto.randomUUID() },
)

const emit = defineEmits<{ read: [unread: number] }>()

const state = ref<'loading' | 'error' | 'missing' | 'ready'>('loading')
const dialog = ref<DialogInfo | null>(null)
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
}
const tooLong = computed(() => text.value.trim().length > messageMaxLength)
const end = ref<HTMLElement | null>(null)
const field = ref<HTMLTextAreaElement | null>(null)
const form = ref<HTMLFormElement | null>(null)
const fileInput = ref<HTMLInputElement | null>(null)
const fieldId = `dialog-text-${props.dialogId}`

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

function pageOf(body: unknown): MessagePage | null {
  const page = body as MessagePage | undefined
  return Array.isArray(page?.items) ? page : null
}

function own(message: ChatMessage): boolean {
  return message.state !== undefined || message.senderAccountId !== dialog.value?.peerAccountId
}

async function toEnd() {
  await nextTick()
  end.value?.scrollIntoView?.({ block: 'end' })
}

async function markRead() {
  const unread = unreadMessagesOf(await props.api.markRead(props.dialogId))
  if (unread !== null) emit('read', unread)
}

async function load() {
  state.value = 'loading'
  const [info, page] = await Promise.all([
    props.api.dialog(props.dialogId),
    props.api.messages(props.dialogId),
  ])
  if (info.status === 404) {
    state.value = 'missing'
    return
  }
  const items = page.status === 200 ? pageOf(page.body) : null
  if (info.status !== 200 || !items) {
    state.value = 'error'
    return
  }
  dialog.value = info.body as DialogInfo
  messages.value = mergeMessages(
    messages.value.filter((m) => m.state),
    items.items,
  )
  cursor.value = items.nextCursor ?? null
  olderFailed.value = false
  state.value = 'ready'
  await toEnd()
  await markRead()
}

async function loadOlder() {
  if (!cursor.value || loadingOlder.value) return
  loadingOlder.value = true
  const result = await props.api.messages(props.dialogId, cursor.value)
  loadingOlder.value = false
  const page = result.status === 200 ? pageOf(result.body) : null
  if (!page) {
    olderFailed.value = true
    return
  }
  olderFailed.value = false
  messages.value = mergeMessages(messages.value, page.items)
  cursor.value = page.nextCursor ?? null
}

// After a break the events said meanwhile are lost: the newest page is read again and merged in.
async function catchUp() {
  if (state.value !== 'ready') return
  const page = pageOf((await props.api.messages(props.dialogId)).body)
  if (!page) return
  const before = messages.value.length
  messages.value = mergeMessages(messages.value, page.items)
  if (messages.value.length > before) {
    await toEnd()
    await markRead()
  }
}

async function receive(message: DirectMessage) {
  if (state.value !== 'ready' || message.dialogId !== props.dialogId) return
  const known = messages.value.some((m) => m.id === message.id)
  messages.value = mergeMessages(messages.value, [message])
  if (known) return
  await toEnd()
  if (message.senderAccountId === dialog.value?.peerAccountId) await markRead()
}

async function deliver(pending: ChatMessage) {
  const key = pending.clientId!
  const images = pending.images.map((image) => image.id)
  const result = await sendWithRetry(
    () => props.api.send(props.dialogId, pending.text, key, images),
    props.wait,
  )
  if (result.status === 200 || result.status === 201) {
    refusal.value = null
    messages.value = mergeMessages(messages.value, [result.body as DirectMessage])
    return
  }
  const refused = sendRefusal(result)
  if (refused) refusal.value = refused
  messages.value = messages.value.map((m) =>
    m.clientId === key && m.state ? { ...m, state: refused ? 'refused' : 'failed' } : m,
  )
}

async function submit() {
  const value = text.value.trim()
  if (!sendable.value) return
  const pending = pendingMessage(props.dialogId, value, props.newKey(), new Date(), ready.value)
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

let stop: (() => void) | null = null
onMounted(() => {
  if (props.channel) {
    const offEvent = props.channel.on((event) => {
      if (!event.topic.startsWith('account:')) return
      if (event.type === messageSentType) void receive(event.data as DirectMessage)
      else if (event.type === dialogReadType) {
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
  for (const url of objectUrls) URL.revokeObjectURL(url)
})

const name = computed(() => (dialog.value ? peerName(dialog.value) : ''))
const hasOlder = computed(() => cursor.value !== null)
</script>

<template>
  <div class="dialog" data-testid="dialog-screen" :aria-busy="state === 'loading'">
    <header class="dialog__header">
      <NuxtLink to="/messages" class="dialog__back" data-testid="dialog-back">
        <span aria-hidden="true">←</span>
        <span class="visually-hidden">{{ t('messages.dialog.back') }}</span>
      </NuxtLink>
      <template v-if="dialog">
        <UiAvatar :name="name" :sources="dialog.peer.avatarSources" size="sm" decorative />
        <h1 class="dialog__name" data-testid="dialog-peer">{{ name }}</h1>
      </template>
      <h1 v-else class="dialog__name">{{ t('messages.dialog.title') }}</h1>
    </header>

    <div v-if="state === 'loading'" class="dialog__messages" data-testid="dialog-loading">
      <span class="visually-hidden" role="status">{{ t('messages.dialog.loading') }}</span>
      <UiSkeleton v-for="n in 4" :key="n" size="lg" :width="n % 2 ? '60%' : '45%'" />
    </div>

    <UiState v-else-if="state === 'missing'" tone="not-found" data-testid="dialog-missing">
      {{ t('messages.dialog.missing') }}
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
            :class="['dialog__message', { 'dialog__message--own': own(message) }]"
            data-testid="dialog-message"
            :data-state="message.state ?? 'sent'"
            :data-own="own(message)"
          >
            <MessageImages v-if="message.images.length > 0" :dialog-id="dialogId" :images="message.images" />
            <p v-if="message.text" class="dialog__text" dir="auto" data-testid="dialog-message-text">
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
              <time v-else :datetime="message.sentAt">{{ timeFormat.format(new Date(message.sentAt)) }}</time>
            </span>
          </li>
        </ol>
      </div>
      <div ref="end" aria-hidden="true" />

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

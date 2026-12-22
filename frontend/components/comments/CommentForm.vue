<script setup lang="ts">
// The form of a comment (E09-03, FR-COMMENT, docs/ui/comments.md, ADR-0056). Under the post it is the folded field
// «Комментарий…» that opens on a press; under a comment it is the reply form, open at once. A guest's press opens the
// sign-in window instead. The text waits in a local draft while it is written; on «Отправить» (or Ctrl+Enter) the
// comment goes into the tree at once and the form empties. A failed send gives the text back with the reason.
// The buttons «Фото или GIF» and «Видео» attach files (E09-10, ADR-0139): each is uploaded at once and shown under
// the field with «Убрать»; up to four pictures or one video, as the server allows. A comment of attachments alone may
// go without text. Attachments are not kept in the draft: a reload drops them, the uploaded files stay the person's.
// «GIF» (E06-11, ADR-0162), shown only when the API says the search is on, opens the picker: a picked GIF is copied
// into the storage as the person's picture and attached like an uploaded one.
// `@` and the start of a name open the suggestion of mentions under the field (E09-11, ADR-0165): the people of this
// discussion first, then blogs found. A picked name stands for its blog's id; the draft and the send hold the mention.
// On a phone (E09-16, useBottomForm, ADR-0226) the form opened by the person is pinned to the bottom of the screen above
// the keyboard, with a line saying whom it answers and a button that closes it; «Комментарий…» and «Ответить» keep their
// place in the page meanwhile, so nothing moves. A form the page opened by itself is pinned once its field is pressed.
import { computed, inject, nextTick, onMounted, ref, watch } from 'vue'
import { X } from 'lucide-vue-next'
import UiButton from '../ui/UiButton.vue'
import { commentTreeKey, formTarget } from './context'
import { commentDraftKey, draftStorage, readCommentDraft, saveCommentDraft } from '../../utils/comment-draft'
import {
  attachable,
  maxCommentImages,
  measureImage,
  uploadMessage,
  type AttachmentKind,
  type CommentAttachmentDraft,
} from '../../utils/comment-attachments'
import { videoAccept } from '../../editor/media-kinds'
import GifPicker from './GifPicker.vue'
import CommentMentionSuggest from './CommentMentionSuggest.vue'
import { composeMentions, splitMentions } from '../../utils/comment-mentions'
import type { MentionSuggestion } from '../../api/comment-mentions'
import { gifPreviewPath, type GifView } from '../../api/gifs'
import { useBottomForm } from '../../composables/useBottomForm'
import { keepFocus } from '../../utils/focus'
import { apiBaseKey } from '../../utils/post-blocks'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    parentId?: string | null
    /** Whom the reply answers: said over the field where the form stands apart from the comment. */
    to?: string
    inviting?: boolean
  }>(),
  { parentId: null, to: '', inviting: false },
)

const emit = defineEmits<{ close: [] }>()

/** The longest text the server takes (CommentRules.MaxTextLength). */
const maxLength = 5000

const tree = inject(commentTreeKey)!
const reply = computed(() => props.parentId !== null)
const target = computed(() => formTarget(props.parentId))
const draftKey = computed(() => commentDraftKey(tree.postId.value, props.parentId))
const failure = computed(() => tree.failures.value[target.value])
const fieldId = computed(() => `comment-form-${target.value}`)

const restored = splitMentions(failure.value?.text || readCommentDraft(draftStorage(), draftKey.value))
const text = ref(restored.text)
// The names picked from the suggestion and the blogs they stand for.
let mentioned = restored.picked
const open = ref(
  reply.value ||
    tree.resume.value === target.value ||
    text.value !== '' ||
    (props.inviting && tree.signedIn.value),
)
const root = ref<HTMLElement>()
const field = ref<HTMLTextAreaElement>()
const panel = ref<HTMLElement>()
const attachments = ref<CommentAttachmentDraft[]>(failure.value?.attachments ?? [])
const uploading = computed(() => attachments.value.some((draft) => draft.status === 'uploading'))
const ready = computed(() => attachments.value.filter((draft) => draft.status === 'ready'))
const blank = computed(() => text.value.trim() === '' && ready.value.length === 0)
const allowed = computed(() => attachable(attachments.value))
const imageInput = ref<HTMLInputElement>()
const videoInput = ref<HTMLInputElement>()
let picked = 0
const apiBase = inject(apiBaseKey, '')
const gifsOn = ref(false)
const gifPicker = ref(false)

onMounted(async () => {
  if (tree.gifs && tree.signedIn.value) gifsOn.value = await tree.gifs.status()
})

async function attachGif(gif: GifView) {
  const gifs = tree.gifs
  if (!gifs || !attachable(attachments.value).image) return
  const draft: CommentAttachmentDraft = {
    key: `a${++picked}`,
    kind: 'image',
    preview: apiBase + gifPreviewPath(gif.ref),
    status: 'uploading',
  }
  attachments.value = [...attachments.value, draft]
  const outcome = await gifs.pick(gif.ref)
  if (!attachments.value.some((item) => item.key === draft.key)) return
  if (outcome.status === 'picked')
    change(draft, { status: 'ready', media: outcome.media, width: gif.width, height: gif.height })
  else change(draft, { status: 'error', message: t('gifs.pickFailed') })
  if (failure.value && !blocked.value) tree.dismiss(target.value)
}

const { isPhone, pinned, keyboard, style, claim, taken } = useBottomForm({
  id: target,
  open,
  panel,
  // The comment answered, without its replies: from its head to the line of actions over the form.
  subject: () => {
    const last = root.value?.previousElementSibling
    if (!reply.value || !last) return null
    return {
      top: last.parentElement!.getBoundingClientRect().top,
      bottom: last.getBoundingClientRect().bottom,
    }
  },
  // What the draft holds closes; attachments, or a text no storage keeps, wait in the page where the form stands.
  leave: () => {
    const kept = text.value.trim() === '' || readCommentDraft(draftStorage(), draftKey.value) === stored()
    if (kept && attachments.value.length === 0) close()
  },
})
const titleId = computed(() => `${fieldId.value}-title`)
const describedBy = computed(
  () =>
    [pinned.value && reply.value && titleId.value, failure.value && `${fieldId.value}-error`]
      .filter(Boolean)
      .join(' ') || undefined,
)

/** Pins the form on a phone and goes to its field, the page staying where it is. */
function focus() {
  claim()
  field.value?.focus({ preventScroll: isPhone.value })
}
defineExpose({ focus })

/** Closes the form, its text left in the draft. */
function close() {
  if (reply.value) emit('close')
  else {
    open.value = false
    void keepFocus(root.value, '.comment-form__folded')
  }
}

// A send that failed after the form emptied: its text and attachments come back unless a new one is being written.
watch(failure, (next) => {
  if (!next) return
  if (blank.value && attachments.value.length === 0) {
    const back = splitMentions(next.text)
    text.value = back.text
    mentioned = back.picked
    attachments.value = next.attachments ?? []
    saveCommentDraft(draftStorage(), draftKey.value, next.text)
  }
  open.value = true
  if (!taken()) claim()
})

function pick(kind: AttachmentKind) {
  ;(kind === 'image' ? imageInput : videoInput).value?.click()
}

function change(draft: CommentAttachmentDraft, patch: Partial<CommentAttachmentDraft>) {
  attachments.value = attachments.value.map((item) => (item.key === draft.key ? { ...item, ...patch } : item))
}

async function attach(kind: AttachmentKind, file: File) {
  const preview =
    kind === 'image' && typeof URL.createObjectURL === 'function' ? URL.createObjectURL(file) : ''
  const draft: CommentAttachmentDraft = { key: `a${++picked}`, kind, preview, status: 'uploading' }
  attachments.value = [...attachments.value, draft]
  const [size, outcome] = await Promise.all([
    kind === 'image' ? measureImage(file) : null,
    tree.upload(file, kind),
  ])
  if (!attachments.value.some((item) => item.key === draft.key)) return
  if (outcome.status === 'uploaded')
    change(draft, {
      status: 'ready',
      media: outcome.media,
      width: size?.width ?? 1,
      height: size?.height ?? 1,
    })
  else change(draft, { status: 'error', message: uploadMessage(kind, outcome.status) })
}

function onPicked(kind: AttachmentKind, event: Event) {
  const input = event.target as HTMLInputElement
  const files = [...(input.files ?? [])]
  input.value = ''
  for (const file of files) {
    if (!attachable(attachments.value)[kind]) break
    void attach(kind, file)
  }
  if (failure.value && !blocked.value) tree.dismiss(target.value)
}

function detach(draft: CommentAttachmentDraft) {
  attachments.value = attachments.value.filter((item) => item.key !== draft.key)
}

async function unfold() {
  if (!tree.signedIn.value) {
    tree.signIn(target.value)
    return
  }
  open.value = true
  claim()
  await nextTick()
  focus()
}

// The author blocked the person (E11-06, ADR-0091): the form says so and does not send again, but keeps the text.
const blocked = computed(() => failure.value?.blocked === true)

/** The text with the picked names written as mentions: what the draft keeps and the send carries. */
function stored(): string {
  return composeMentions(text.value, mentioned)
}

function onInput() {
  saveCommentDraft(draftStorage(), draftKey.value, stored())
  if (failure.value && !blocked.value) tree.dismiss(target.value)
}

function submit() {
  if (blank.value || blocked.value || uploading.value) return
  if (!tree.signedIn.value) {
    tree.signIn(target.value)
    return
  }
  // The draft stays until the server keeps the comment; the field empties without wiping it out.
  tree.send(stored(), props.parentId, ready.value)
  text.value = ''
  mentioned = new Map()
  attachments.value = []
  close()
}

async function insertMention(item: MentionSuggestion, start: number, end: number) {
  const after = text.value.slice(end)
  const space = after.startsWith(' ') ? '' : ' '
  text.value = text.value.slice(0, start) + item.label + space + after
  mentioned = new Map(mentioned).set(item.label, item.id)
  onInput()
  await nextTick()
  const caret = start + item.label.length + space.length
  field.value?.focus()
  field.value?.setSelectionRange(caret, caret)
}

function onKeydown(event: KeyboardEvent) {
  if (event.key === 'Enter' && (event.ctrlKey || event.metaKey)) {
    event.preventDefault()
    submit()
  } else if (event.key === 'Escape' && reply.value && !pinned.value) {
    emit('close')
  }
}

onMounted(() => {
  // A reply that failed does not take the keyboard from another form being written in on a phone.
  if (failure.value && taken()) return
  if (reply.value || tree.resume.value === target.value) focus()
})
</script>

<template>
  <div
    ref="root"
    class="comment-form"
    :class="{
      'comment-form--reply': reply,
      'comment-form--pinned': pinned,
      'comment-form--keyboard': keyboard,
    }"
    :data-pinned="pinned ? 'true' : undefined"
    data-testid="comment-form"
  >
    <button
      v-if="!open || (pinned && !reply)"
      type="button"
      class="comment-form__folded"
      data-testid="comment-form-open"
      @click="unfold"
    >
      {{ t('comments.placeholder') }}
    </button>
    <div v-if="open" class="comment-form__box" :style="style">
      <form
        ref="panel"
        class="comment-form__open"
        :aria-labelledby="pinned ? titleId : undefined"
        data-testid="comment-form-panel"
        @submit.prevent="submit"
        @keydown.esc="pinned && close()"
      >
        <div v-if="pinned" class="comment-form__head">
          <p :id="titleId" class="comment-form__title" data-testid="comment-form-title">
            <template v-if="reply"
              >{{ t('comments.replyTo') }} <bdi>{{ to }}</bdi></template
            >
            <template v-else>{{ t('comments.newComment') }}</template>
          </p>
          <button
            type="button"
            class="comment-form__close"
            :aria-label="t('comments.closeForm')"
            data-testid="comment-form-cancel"
            @click="close"
          >
            <X class="comment-form__close-icon" aria-hidden="true" />
          </button>
        </div>
        <label :for="fieldId" class="visually-hidden">{{
          reply ? t('comments.replyText') : t('comments.text')
        }}</label>
        <div class="comment-form__field-wrap">
          <textarea
            :id="fieldId"
            ref="field"
            v-model="text"
            dir="auto"
            class="comment-form__field"
            :placeholder="reply ? t('comments.replyPlaceholder') : t('comments.placeholder')"
            :maxlength="maxLength"
            rows="3"
            :aria-invalid="failure ? 'true' : undefined"
            :aria-describedby="describedBy"
            data-testid="comment-form-text"
            @focus="claim"
            @input="onInput"
            @keydown="onKeydown"
          />
          <CommentMentionSuggest
            v-if="tree.mentions"
            :field="field"
            :post-id="tree.postId.value"
            :source="tree.mentions"
            :above="pinned"
            @pick="insertMention"
          />
        </div>
        <p
          v-if="failure"
          :id="`${fieldId}-error`"
          class="comment-form__error"
          role="alert"
          :data-testid="blocked ? 'comment-form-blocked' : 'comment-form-error'"
        >
          {{ failure.message }}
        </p>
        <ul
          v-if="attachments.length > 0"
          class="comment-form__attachments"
          :aria-label="t('comments.attachments')"
          data-testid="comment-form-attachments"
        >
          <li
            v-for="(draft, index) in attachments"
            :key="draft.key"
            class="comment-form__attachment"
            :data-state="draft.status"
            data-testid="comment-form-attachment"
          >
            <img
              v-if="draft.kind === 'image' && draft.preview"
              :src="draft.preview"
              alt=""
              class="comment-form__thumb"
            />
            <span class="comment-form__attachment-name">{{
              draft.kind === 'image'
                ? t('comments.attachmentImage', { number: index + 1 })
                : t('comments.attachmentVideo')
            }}</span>
            <span v-if="draft.status === 'uploading'" class="comment-form__attachment-note" role="status">{{
              t('comments.attachmentUploading')
            }}</span>
            <span
              v-else-if="draft.status === 'error'"
              class="comment-form__attachment-error"
              role="alert"
              data-testid="comment-form-attachment-error"
              >{{ draft.message }}</span
            >
            <button
              type="button"
              class="comment-form__remove"
              :aria-label="t('comments.attachmentRemove')"
              data-testid="comment-form-attachment-remove"
              @click="detach(draft)"
            >
              ×
            </button>
          </li>
        </ul>
        <div class="comment-form__actions">
          <div class="comment-form__attach">
            <input
              ref="imageInput"
              type="file"
              accept="image/*"
              multiple
              hidden
              data-testid="comment-form-photo-input"
              @change="onPicked('image', $event)"
            />
            <input
              ref="videoInput"
              type="file"
              :accept="videoAccept"
              hidden
              data-testid="comment-form-video-input"
              @change="onPicked('video', $event)"
            />
            <UiButton
              variant="ghost"
              size="sm"
              :disabled="!allowed.image || blocked"
              :title="allowed.image ? undefined : t('comments.attachmentLimit', { max: maxCommentImages })"
              data-testid="comment-form-photo"
              @click="pick('image')"
            >
              {{ t('comments.attachPhoto') }}
            </UiButton>
            <UiButton
              variant="ghost"
              size="sm"
              :disabled="!allowed.video || blocked"
              :title="allowed.video ? undefined : t('comments.attachmentLimit', { max: maxCommentImages })"
              data-testid="comment-form-video"
              @click="pick('video')"
            >
              {{ t('comments.attachVideo') }}
            </UiButton>
            <UiButton
              v-if="gifsOn"
              variant="ghost"
              size="sm"
              :disabled="!allowed.image || blocked"
              :title="allowed.image ? undefined : t('comments.attachmentLimit', { max: maxCommentImages })"
              data-testid="comment-form-gif"
              @click="gifPicker = true"
            >
              {{ t('comments.attachGif') }}
            </UiButton>
            <GifPicker
              v-if="gifsOn && tree.gifs"
              v-model:open="gifPicker"
              :gifs="tree.gifs"
              @pick="attachGif"
            />
          </div>
          <UiButton
            v-if="reply && !pinned"
            variant="ghost"
            size="sm"
            data-testid="comment-form-cancel"
            @click="emit('close')"
          >
            {{ t('actions.cancel') }}
          </UiButton>
          <UiButton
            type="submit"
            size="sm"
            :disabled="blank || blocked || uploading"
            data-testid="comment-form-send"
            >{{ t('actions.send') }}</UiButton
          >
        </div>
      </form>
    </div>
  </div>
</template>

<style scoped>
.comment-form {
  min-width: 0;
}

.comment-form--reply {
  margin-top: var(--space-2);
}

.comment-form__folded {
  width: 100%;
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-muted);
  font: inherit;
  text-align: left;
  cursor: text;
}

.comment-form__folded:hover {
  border-color: var(--color-border-strong);
}

.comment-form__open {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.comment-form__field-wrap {
  position: relative;
}

.comment-form__field {
  box-sizing: border-box;
  width: 100%;
  min-height: calc(var(--size-touch) * 2);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  font-size: var(--font-size-md);
  resize: vertical;
}

.comment-form__field:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

.comment-form__field[aria-invalid='true'] {
  border-color: var(--color-danger);
}

.comment-form__error {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.comment-form__actions {
  display: flex;
  flex-wrap: wrap;
  justify-content: flex-end;
  gap: var(--space-2);
}

/* The attach buttons stand at the start of the row, the send at its end (E09-10). */
.comment-form__attach {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1);
  margin-right: auto;
}

.comment-form__attachments {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  padding: 0;
  list-style: none;
}

.comment-form__attachment {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-width: 0;
  font-size: var(--font-size-sm);
}

.comment-form__thumb {
  width: var(--size-touch);
  height: var(--size-touch);
  border-radius: var(--radius-sm);
  object-fit: cover;
}

.comment-form__attachment-name {
  flex: none;
}

.comment-form__attachment-note {
  color: var(--color-muted);
}

.comment-form__attachment-error {
  min-width: 0;
  color: var(--color-danger);
}

.comment-form__remove {
  flex: none;
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  margin-left: auto;
  border: none;
  background: none;
  color: var(--color-muted);
  font: inherit;
  font-size: var(--font-size-md);
  cursor: pointer;
}

.comment-form__remove:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
}

/*
 * Pinned to the bottom of a phone (E09-16, ADR-0226): the box is the visible part of the window, the form stands at its
 * end. Over the bottom bar and the header, under the menus, sheets and windows.
 */
.comment-form--pinned.comment-form--reply {
  display: contents;
}

.comment-form--pinned .comment-form__box {
  position: fixed;
  inset: 0;
  z-index: 15;
  display: flex;
  flex-direction: column;
  justify-content: flex-end;
  pointer-events: none;
}

.comment-form--pinned .comment-form__open {
  box-sizing: border-box;
  max-height: 100%;
  padding: var(--space-1) calc(var(--space-4) + env(safe-area-inset-right))
    calc(var(--space-2) + env(safe-area-inset-bottom)) calc(var(--space-4) + env(safe-area-inset-left));
  border-top: var(--size-border) solid var(--color-border);
  background: var(--color-surface);
  box-shadow: 0 calc(-1 * var(--space-1)) var(--space-3) var(--color-shadow);
  pointer-events: auto;
}

/* The keyboard covers the home indicator. */
.comment-form--keyboard .comment-form__open {
  padding-bottom: var(--space-2);
}

.comment-form__head {
  display: flex;
  flex: none;
  align-items: center;
  gap: var(--space-2);
  margin-bottom: calc(-1 * var(--space-1));
}

.comment-form__title {
  flex: 1;
  min-width: 0;
  margin: 0;
  overflow: hidden;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.comment-form__close {
  display: inline-flex;
  flex: none;
  align-items: center;
  justify-content: center;
  width: var(--size-touch);
  height: var(--size-touch);
  margin-right: calc(-1 * var(--space-3));
  border: 0;
  border-radius: var(--radius-md);
  background: none;
  color: var(--color-muted);
  cursor: pointer;
}

.comment-form__close:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
}

.comment-form__close-icon {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

/* A long text scrolls inside the field; it starts as one line where the browser can grow a field with its text. */
.comment-form--pinned .comment-form__field-wrap {
  display: flex;
  flex: 0 1 auto;
  min-height: var(--size-touch);
}

.comment-form--pinned .comment-form__field {
  min-height: var(--size-touch);
  max-height: calc(3 * var(--size-touch));
  resize: none;
  field-sizing: content;
}

.comment-form--pinned .comment-form__attachments {
  flex: 0 1 auto;
  min-height: var(--size-touch);
  max-height: calc(2.5 * var(--size-touch));
  overflow-y: auto;
}

.comment-form--pinned .comment-form__actions,
.comment-form--pinned .comment-form__error {
  flex: none;
}
</style>

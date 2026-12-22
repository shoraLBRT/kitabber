<script setup lang="ts">
// A new post in the editor window (E05-09, FR-EDITOR, docs/ui/editor.md, ADR-0046): the optional title, the topic
// or «Без темы» (the author's own blog), the blocks, and «Опубликовать». The button waits for a block with text; the
// title's length is checked here too, and the server checks everything again (an empty post, the title, the size of
// the post and of a block). Its field errors are shown under the title or above the blocks with the focus on the
// first one; any other refusal is a toast and the window stays open. Ctrl+Enter publishes. A published post is the
// page's to open (`published` with the post's address). `initial` starts the post from what the quick post above the
// feed handed over with «Развернуть» (E05-29, ADR-0055). With `saveDraft` the post is a draft with autosave (E05-22,
// ADR-0131): the text is kept in the browser at once and on the server a moment later, the footer says where it is,
// `draft` reopens a saved draft, an unsaved text from the browser comes back over it, and a draft changed in another
// tab is not overwritten — the text here becomes a separate draft and the editor says so. «Предпросмотр» (E05-23,
// ADR-0149) saves the text first and shows the saved draft as the post page draws it, in the views of a computer and a
// phone (PostPreview); a guest gets the sign-in window instead, a failed save a toast. Over the title, the settings of
// publishing (E05-24, ADR-0150, PostSettings): the post's own cover and who may comment, saved with the draft.
// With `edit` and `saveEdit` the editor changes a published post (E07-16, ADR-0157): nothing goes to the server while
// the author types — the browser keeps the unsaved edit (utils/post-edit.ts) and brings it back after a closed tab —
// and «Сохранить» saves it once, naming the revision it was written from. A post changed meanwhile elsewhere is not
// overwritten: the editor says so, keeps the text and offers to copy it or open the current version. The topic stays,
// there is no preview, and leaving with unsaved edits asks first (`beforeunload` here, the page's route guard reads
// `unsaved`). «?» in the header and Ctrl+/ show «Горячие клавиши» (EditorShortcuts, E05-25, ADR-0161). A reply post
// (E07-10, ADR-0163) shows the post it answers at the top as an embedded post's card: `replyToId` of a new reply
// (/write?reply=<id>, looked up here; a repost stands for its original), or the target the draft or the post keeps;
// the new draft names it once.
import { ChevronDown, CircleQuestionMark, Redo2, Undo2 } from 'lucide-vue-next'
import { computed, nextTick, onBeforeUnmount, onMounted, ref, useId, watch } from 'vue'
import BlockEditor from './BlockEditor.vue'
import EditorKeyboardBar from './EditorKeyboardBar.vue'
import EditorShortcuts from './EditorShortcuts.vue'
import EditorWindow from './EditorWindow.vue'
import PostPreview from './PostPreview.vue'
import PostSettings from './PostSettings.vue'
import EmbeddedPostCard from '../post/EmbeddedPostCard.vue'
import { replyCardOf, type ReplyTarget } from '../../api/replies'
import type { PostLookup, CommentPolicy } from '../../api/posts'
import UiButton from '../ui/UiButton.vue'
import UiMenu from '../ui/UiMenu.vue'
import { emptyDocument, isEmptyDocument, type PostDocument } from '../../editor/document'
import type { CreateEngine } from '../../editor/engine'
import { postTitleMaxLength, titleLength } from '../../editor/publish'
import { helpHotkey, matchesCombo } from '../../editor/shortcuts'
import type { PublishInput, PublishOutcome } from '../../api/publish'
import type { Draft, DraftSaveInput, DraftSaveOutcome } from '../../api/drafts'
import type { EditablePost, PostEditInput, PostEditOutcome } from '../../api/post-edit'
import { editText, forgetPostEdit, keepPostEdit, recoverPostEdit } from '../../utils/post-edit'
import { useDraftAutosave, type DraftContent } from '../../composables/useDraftAutosave'
import { draftStorage } from '../../utils/comment-draft'
import { forgetPostDraft, newPostDraftTab, recoverPostDrafts, savePostDraft } from '../../utils/post-draft'
import type { Topic } from '../../api/topics'
import type { TopicRulesLookup } from '../../api/topic-management'
import type { ImageUpload } from '../../editor/image'
import type { VideoConfig } from '../../editor/video-processing'
import type { AttachmentToolConfig } from '../../editor/attachment'
import type { QuickPostHandoff } from '../../editor/quick-post'
import { useToast } from '../../composables/useToast'
import { t } from '../../i18n'

const props = defineProps<{
  topics: Topic[]
  publish: (input: PublishInput) => Promise<PublishOutcome>
  createEngine?: CreateEngine
  /** Uploads a picture of the «Фото» block (E05-06, ADR-0049). */
  uploadImage?: (file: File) => Promise<ImageUpload>
  /** Uploads a video of the «Видео» block and follows its processing (E06-14, ADR-0136). */
  video?: VideoConfig
  /** Uploads the file of an «Аудио» or «Файл» block (E05-18, ADR-0158). */
  attachment?: AttachmentToolConfig
  /** What the quick post above the feed hands over with «Развернуть» (E05-29, ADR-0055): the start of the post. */
  initial?: QuickPostHandoff | null
  /** The topic chosen at the start, such as «Написать в тему» on a topic page (E11-01); the quick post's wins. */
  topicId?: string | null
  /** «Кто может комментировать по умолчанию» of the author's blog (ADR-0166): what a new post starts with. */
  defaultComments?: CommentPolicy | null
  /** Autosaves the post as a draft (E05-22, ADR-0131); without it nothing is kept between visits. */
  saveDraft?: (input: DraftSaveInput) => Promise<DraftSaveOutcome>
  /** The saved draft the address names (/write?draft=<id>); `null` when the server does not have it. */
  draft?: Draft | null
  /** The draft the address names, also when the server no longer has it. */
  draftKey?: string | null
  /** The author's published post opened for editing (/write?post=<id>, E07-16, ADR-0157). */
  edit?: EditablePost | null
  /** Saves the edit of `edit` with «Сохранить»; with both the editor edits instead of publishing. */
  saveEdit?: (input: PostEditInput) => Promise<PostEditOutcome>
  /** The post a new reply answers (/write?reply=<id>, E07-10, ADR-0163); a draft or a post keeps its own. */
  replyToId?: string | null
  /** Reads the rules of the chosen topic (E11-10, ADR-0197); without it the editor shows none. */
  loadTopicRules?: (topicId: string) => Promise<TopicRulesLookup>
}>()

const emit = defineEmits<{
  close: []
  published: [path: string]
  unauthorized: []
  draft: [id: string]
  saved: [path: string]
}>()

// The browser's copy of a text not yet on the server (utils/post-draft.ts) wins over the server's draft; the quick
// post's hand-off is a new start. Every editor keeps its own copy (`tab`); of the copies other tabs left, the newest
// one written from the server's revision comes back here and the others are kept as separate drafts once mounted.
const editing = Boolean(props.edit && props.saveEdit)
const storage = props.saveDraft || editing ? draftStorage() : undefined
const tab = newPostDraftTab()
const recovered =
  props.saveDraft && !props.initial
    ? recoverPostDrafts(storage, props.draft?.id ?? props.draftKey ?? null, props.draft?.revision ?? null)
    : { restored: null, apart: [] }
const restored = recovered.restored ? { ...recovered.restored.draft } : null
if (recovered.restored && restored) {
  // The copy moves to this editor; the server's draft gone, the text becomes a new one.
  forgetPostDraft(storage, restored.draftId, recovered.restored.tab)
  if (restored.draftId && !props.draft) Object.assign(restored, { draftId: null, revision: null })
  savePostDraft(storage, restored, tab)
}
// An unsaved edit of the published post left in the browser comes back here, with the revision it was written from.
const editRecord = editing ? recoverPostEdit(storage, props.edit!.id) : null
const editRestored = editRecord ? { ...editRecord.edit } : null
if (editRecord && editRestored) {
  forgetPostEdit(storage, editRestored.postId, editRecord.tab)
  keepPostEdit(storage, editRestored, tab)
}
const editRevision = editRestored?.revision ?? props.edit?.revision ?? 0
// The edit differs from the saved post (or came back from the browser) and has not been saved yet.
const unsaved = ref(Boolean(editRestored))
const editConflict = ref(false)
// What the editor opened: the published post to edit, or the saved draft.
const opened = editing ? props.edit! : (props.draft ?? null)

const noTopic = 'none'
// A copy through JSON: the hand-off comes from the page's reactive state, which structuredClone cannot copy.
const copy = <T,>(value: T): T => JSON.parse(JSON.stringify(value))
const document = ref<PostDocument>(
  copy(editRestored?.body ?? restored?.body ?? opened?.body ?? props.initial?.document ?? emptyDocument()),
)
// The blocks start in the browser only; the title and the topic of the browser's copy come back once the page is
// mounted, so the server's render matches the first one here.
const title = ref(opened?.title ?? '')
// A saved draft keeps its blog, a topic or the author's own one (shown as «Без темы»).
const topicId = ref<string | null>(opened ? opened.blogId : (props.initial?.topicId ?? props.topicId ?? null))
// The settings of publishing (ADR-0150): a saved draft keeps its own; the browser's copy wins once mounted.
const cover = ref<string | null>(opened?.cover?.media ?? null)
// A new post starts with the default of the author's blog (ADR-0166).
const comments = ref<CommentPolicy>(opened?.comments ?? props.defaultComments ?? 'everyone')
// Whether search engines are asked not to index the post (ADR-0228).
const noIndex = ref(opened?.noIndex ?? false)
// The post this one replies to (ADR-0163): kept by the draft or the post, or named by the address of a new reply.
const replyTo = ref<ReplyTarget | null>(
  opened ? (opened.replyTo ?? null) : props.replyToId ? { id: props.replyToId, card: undefined } : null,
)
onMounted(async () => {
  const target = replyTo.value
  if (!target || target.card !== undefined) return
  const look = (id: string) =>
    $fetch<PostLookup>('/bff/post', { query: { post: id } }).catch((): PostLookup => ({ status: 'error' }))
  let lookup = await look(target.id)
  let id = target.id
  // A repost is answered by replying to its original, as the server does.
  if (lookup.status === 'found' && lookup.post.repostOfPostId) {
    id = lookup.post.repostOfPostId
    lookup = await look(id)
  }
  replyTo.value = { id, card: replyCardOf(id, lookup) }
})
const coverSources = computed(() =>
  opened?.cover && opened.cover.media === cover.value ? opened.cover.sources : [],
)
const autosave = props.saveDraft
  ? useDraftAutosave({
      save: (input) =>
        props.saveDraft!({ ...input, ...(replyTo.value ? { replyToPostId: replyTo.value.id } : {}) }),
      storage,
      tab,
      draft: props.draft
        ? {
            id: props.draft.id,
            revision:
              restored?.draftId === props.draft.id
                ? (restored.revision ?? props.draft.revision)
                : props.draft.revision,
            blogId: props.draft.blogId,
          }
        : null,
      onDraft: (id) => {
        if (!publishing.value) emit('draft', id)
      },
    })
  : null
const saveState = computed(() => autosave?.state.value ?? 'idle')
const forkedFrom = computed(() => autosave?.forkedFrom.value ?? null)
const saveLabel = computed(() =>
  editing
    ? unsaved.value
      ? t('editor.editUnsaved')
      : ''
    : {
        idle: '',
        saving: t('editor.draftSaving'),
        saved: t('editor.draftSaved'),
        local: t('editor.draftLocal'),
        failed: t('editor.draftFailed'),
      }[saveState.value],
)
const publishing = ref(false)
// «Горячие клавиши»: the «?» button of the header and Ctrl+/ open it (E05-25, ADR-0161).
const shortcutsOpen = ref(false)
const errors = ref<Record<string, string>>({})
const editor = ref<InstanceType<typeof BlockEditor>>()
const titleField = ref<HTMLTextAreaElement>()
const bodyError = ref<HTMLElement>()
const titleErrorId = useId()
let draftId: string | null = null
const toast = useToast()

const content = (): DraftContent => ({
  title: title.value,
  topicId: topicId.value,
  body: document.value,
  cover: cover.value,
  comments: comments.value,
  noIndex: noIndex.value,
})
// What the editor shows once it is ready is the start, not a change: the engine's own form of the document (an empty
// paragraph, say) is not saved. A text that came back from the browser is sent to the server then.
let shown: string | null = null
watch(
  () => editor.value?.state,
  (state) => {
    if (state !== 'ready' || (!autosave && !editing)) return
    shown = JSON.stringify(content())
    if (restored) autosave?.change(copy(content()))
  },
)
watch(
  [title, topicId, document, cover, comments, noIndex],
  () => {
    if ((!autosave && !editing) || editor.value?.state !== 'ready') return
    const next = JSON.stringify(content())
    const first = shown === null
    if (next === shown) return
    shown = next
    if (first) return
    if (autosave) autosave.change(JSON.parse(next))
    else keepEdit()
  },
  { deep: true },
)

// An edit of the published post stays in the browser only until «Сохранить» (ADR-0157).
function keepEdit() {
  unsaved.value = true
  keepPostEdit(
    storage,
    {
      postId: props.edit!.id,
      revision: editRevision,
      title: title.value,
      body: copy(document.value),
      cover: cover.value,
      comments: comments.value,
      noIndex: noIndex.value,
    },
    tab,
  )
}

async function submitEdit() {
  const post = props.edit!
  publishing.value = true
  try {
    const outcome = await props.saveEdit!({
      postId: post.id,
      revision: editRevision,
      title: title.value.trim() || null,
      blogId: post.blogId,
      body: document.value,
      cover: cover.value,
      comments: comments.value,
      noIndex: noIndex.value,
    })
    if (outcome.status === 'saved') {
      forgetPostEdit(storage, post.id, tab)
      unsaved.value = false
      errors.value = {}
      emit('saved', outcome.path)
      return
    }
    if (outcome.status === 'unauthorized') return emit('unauthorized')
    if (outcome.status === 'conflict') {
      // Changed elsewhere since: nothing is overwritten, the text stays here and in the browser.
      editConflict.value = true
      return
    }
    if (outcome.status === 'invalid' && (outcome.errors.cover || outcome.errors.comments)) {
      if (outcome.errors.cover) cover.value = null
      errors.value = {}
      toast.show(outcome.errors.cover ?? outcome.errors.comments!, { tone: 'error' })
      return
    }
    if (outcome.status === 'invalid' && Object.keys(outcome.errors).length > 0)
      return showErrors(outcome.errors)
    toast.show(outcome.status === 'refused' ? outcome.message : t('editor.editSaveFailed'), { tone: 'error' })
  } finally {
    publishing.value = false
  }
}

async function copyEdit() {
  try {
    await navigator.clipboard.writeText(editText(title.value, document.value))
    toast.show(t('editor.editCopied'), { tone: 'success' })
  } catch {
    toast.show(t('editor.editCopyFailed'), { tone: 'error' })
  }
}

// Closing the tab or reloading with unsaved edits asks first; the edit stays in the browser either way.
function onBeforeUnload(event: BeforeUnloadEvent) {
  if (!unsaved.value) return
  event.preventDefault()
  event.returnValue = ''
}

const topicName = computed(
  () => props.topics.find((topic) => topic.id === topicId.value)?.name ?? t('editor.noTopic'),
)
const topicItems = computed(() => [
  { id: noTopic, label: t('editor.noTopic') },
  ...props.topics.map((topic) => ({ id: topic.id, label: topic.name })),
])
const empty = computed(() => isEmptyDocument(document.value))
const blockErrors = computed(() =>
  Object.entries(errors.value)
    .filter(([field]) => field === 'body' || field.startsWith('body.'))
    .map(([, message]) => message),
)

function chooseTopic(id: string) {
  topicId.value = id === noTopic ? null : id
}

// The rules of the chosen topic (E11-10, ADR-0197) are read in the browser once it is chosen, so the author sees them
// before publishing there. An answer for a topic no longer chosen is dropped; a topic without rules shows nothing.
type RulesState =
  { status: 'none' } | { status: 'loading' } | { status: 'error' } | { status: 'found'; rules: string }
const topicRules = ref<RulesState>({ status: 'none' })
let rulesRequest = 0

async function readTopicRules() {
  const id = topicId.value
  const request = ++rulesRequest
  if (!id || editing || !props.loadTopicRules) {
    topicRules.value = { status: 'none' }
    return
  }
  topicRules.value = { status: 'loading' }
  const found = await props.loadTopicRules(id)
  if (request !== rulesRequest) return
  topicRules.value =
    found.status === 'error'
      ? { status: 'error' }
      : found.rules
        ? { status: 'found', rules: found.rules }
        : { status: 'none' }
}

onMounted(() => {
  watch(topicId, () => void readTopicRules(), { immediate: true })
})

// The title is one line: Enter goes on to the text.
function onTitleKeydown(event: KeyboardEvent) {
  if (event.key !== 'Enter' || event.ctrlKey || event.metaKey) return
  event.preventDefault()
  titleField.value
    ?.closest('[role="dialog"]')
    ?.querySelector<HTMLElement>('[contenteditable="true"]')
    ?.focus()
}

function onTitleInput() {
  if (errors.value.title) errors.value = { ...errors.value, title: '' }
}

async function showErrors(next: Record<string, string>) {
  errors.value = next
  await nextTick()
  if (next.title) titleField.value?.focus()
  else bodyError.value?.focus()
}

async function submit() {
  if (publishing.value) return
  await editor.value?.flush()
  if (isEmptyDocument(document.value)) return
  if (titleLength(title.value) > postTitleMaxLength)
    return showErrors({ title: t('editor.titleTooLong', { max: postTitleMaxLength }) })
  if (editing) return submitEdit()

  publishing.value = true
  let published = false
  try {
    // The last change goes to the draft first, so publishing names the revision the server has.
    await nextTick()
    await autosave?.flush()
    const outcome = await props.publish({
      draftId: autosave?.draftId() ?? draftId,
      revision: autosave?.revision() ?? null,
      title: title.value.trim() || null,
      blogId: topicId.value,
      body: document.value,
      cover: cover.value,
      comments: comments.value,
      noIndex: noIndex.value,
      ...(replyTo.value ? { replyToPostId: replyTo.value.id } : {}),
    })
    if (outcome.status === 'published') {
      published = true
      autosave?.stop()
      errors.value = {}
      emit('published', outcome.path)
      return
    }
    if (outcome.status === 'unauthorized') return emit('unauthorized')
    if (outcome.status === 'conflict') {
      // Another tab changed the draft a moment ago: the text here becomes a draft of its own, nothing is published.
      toast.show(t('editor.draftConflict'), { tone: 'error' })
      autosave?.change(copy(content()))
      await autosave?.flush()
      return
    }
    draftId = outcome.draftId
    if (draftId) autosave?.adopt(draftId, outcome.revision ?? null)
    if (outcome.status === 'invalid' && (outcome.errors.cover || outcome.errors.comments)) {
      // The cover is no longer the author's upload (ADR-0150): it is taken off, the text stays.
      if (outcome.errors.cover) cover.value = null
      errors.value = {}
      toast.show(outcome.errors.cover ?? outcome.errors.comments!, { tone: 'error' })
      return
    }
    if (outcome.status === 'invalid' && Object.keys(outcome.errors).some((field) => field !== 'blogId'))
      return showErrors(outcome.errors)
    errors.value = {}
    toast.show(
      outcome.status === 'email-not-confirmed'
        ? t('editor.emailNotConfirmed')
        : outcome.status === 'refused'
          ? outcome.message
          : outcome.status === 'invalid'
            ? t('editor.topicUnavailable')
            : t('editor.publishFailed'),
      { tone: 'error' },
    )
  } finally {
    publishing.value = false
    // The address waited while publishing (a change of it would race the move to the post): the draft is kept.
    const kept = autosave?.draftId()
    if (kept && !published) emit('draft', kept)
  }
}

const previewOpen = ref(false)
const previewing = ref(false)
const previewed = ref<{ id: string; revision: number | null } | null>(null)

// The preview shows what the server keeps (its pictures, mentions, link cards and polls): the last change goes first.
async function openPreview() {
  if (previewing.value || !autosave) return
  previewing.value = true
  try {
    await editor.value?.flush()
    await nextTick()
    await autosave.flush()
    const id = autosave.draftId()
    if (autosave.state.value === 'local') return emit('unauthorized')
    if (!id || autosave.state.value === 'failed') {
      toast.show(t('editor.previewFailed'), { tone: 'error' })
      return
    }
    previewed.value = { id, revision: autosave.revision() }
    previewOpen.value = true
  } finally {
    previewing.value = false
  }
}

function onKeydown(event: KeyboardEvent) {
  // Ctrl+/ (⌘/ on a Mac) opens «Горячие клавиши» while the focus is in the editor window (E05-25, ADR-0161).
  if (matchesCombo(event, helpHotkey)) {
    const scope = titleField.value?.closest('[role="dialog"]')
    const target = event.target instanceof Node ? event.target : null
    if (!scope || !(target === window.document.body || (target && scope.contains(target)))) return
    // Editor.js would open the block's settings on Ctrl+/ too.
    event.preventDefault()
    event.stopPropagation()
    shortcutsOpen.value = true
    return
  }
  if (event.key !== 'Enter' || !(event.ctrlKey || event.metaKey)) return
  event.preventDefault()
  void submit()
}

// Another tab's copy that lost to the one in the editor goes to the server as a draft of its own, the way a tab that
// lost a conflict keeps its text; the browser keeps it until the server has it.
async function keepApart({ tab: from, draft }: (typeof recovered.apart)[number]) {
  const outcome = await autosave?.saveApart({
    title: draft.title,
    topicId: draft.topicId,
    body: draft.body,
    cover: draft.cover ?? null,
    comments: draft.comments,
    noIndex: draft.noIndex,
  })
  if (outcome?.status === 'saved') forgetPostDraft(storage, draft.draftId, from)
}

onMounted(() => {
  window.document.addEventListener('keydown', onKeydown, true)
  if (editing) window.addEventListener('beforeunload', onBeforeUnload)
  if (editRestored) {
    title.value = editRestored.title
    cover.value = editRestored.cover
    comments.value = editRestored.comments
    noIndex.value = editRestored.noIndex ?? noIndex.value
  }
  if (restored) {
    title.value = restored.title
    topicId.value = restored.topicId
    if (restored.cover !== undefined) cover.value = restored.cover
    if (restored.comments) comments.value = restored.comments
    if (restored.noIndex !== undefined) noIndex.value = restored.noIndex
  }
  for (const record of recovered.apart) void keepApart(record)
})
onBeforeUnmount(() => {
  window.document.removeEventListener('keydown', onKeydown, true)
  window.removeEventListener('beforeunload', onBeforeUnload)
  autosave?.dispose()
})

defineExpose({ unsaved })
</script>

<template>
  <EditorWindow :title="editing ? t('editor.editTitle') : t('post.new')" @close="emit('close')">
    <template #actions>
      <UiMenu
        v-if="!editing"
        :items="topicItems"
        :label="t('editor.topic', { name: topicName })"
        class="post-editor__topic"
        data-testid="editor-topic"
        @select="chooseTopic"
      >
        <template #trigger>
          <span class="post-editor__topic-name">{{ topicName }}</span>
          <ChevronDown class="post-editor__chevron" aria-hidden="true" />
        </template>
      </UiMenu>
      <button
        type="button"
        class="editor-window__button"
        :aria-label="t('editor.undo')"
        :title="t('editor.undoHint')"
        data-testid="editor-undo"
        :disabled="!editor?.canUndo"
        @click="editor?.undo()"
      >
        <Undo2 aria-hidden="true" />
      </button>
      <button
        type="button"
        class="editor-window__button"
        :aria-label="t('editor.redo')"
        :title="t('editor.redoHint')"
        data-testid="editor-redo"
        :disabled="!editor?.canRedo"
        @click="editor?.redo()"
      >
        <Redo2 aria-hidden="true" />
      </button>
      <button
        type="button"
        class="editor-window__button"
        :aria-label="t('editor.shortcuts')"
        :title="t('editor.shortcutsHint')"
        aria-haspopup="dialog"
        data-testid="editor-shortcuts-open"
        @click="shortcutsOpen = true"
      >
        <CircleQuestionMark aria-hidden="true" />
      </button>
    </template>

    <details
      v-if="topicRules.status === 'found'"
      class="post-editor__rules"
      open
      data-testid="editor-topic-rules"
    >
      <summary class="post-editor__rules-title">{{ t('editor.topicRules', { name: topicName }) }}</summary>
      <p dir="auto" class="post-editor__rules-text" data-testid="editor-topic-rules-text">
        {{ topicRules.rules }}
      </p>
    </details>
    <p
      v-else-if="topicRules.status === 'loading'"
      class="post-editor__notice"
      role="status"
      data-testid="editor-topic-rules-loading"
    >
      {{ t('editor.topicRulesLoading') }}
    </p>
    <p
      v-else-if="topicRules.status === 'error'"
      class="post-editor__notice"
      role="alert"
      data-testid="editor-topic-rules-error"
    >
      {{ t('editor.topicRulesFailed') }}
      <span class="post-editor__notice-actions">
        <UiButton variant="secondary" data-testid="editor-topic-rules-retry" @click="readTopicRules">
          {{ t('common.retry') }}
        </UiButton>
      </span>
    </p>
    <p
      v-if="editConflict && edit"
      class="post-editor__notice"
      role="alert"
      data-testid="editor-edit-conflict"
    >
      {{ t('editor.editConflict') }}
      <span class="post-editor__notice-actions">
        <UiButton variant="secondary" data-testid="editor-edit-copy" @click="copyEdit">
          {{ t('editor.editCopy') }}
        </UiButton>
        <a :href="edit.path" target="_blank" rel="noopener" data-testid="editor-edit-current">
          {{ t('editor.editOpenCurrent') }}
        </a>
      </span>
    </p>
    <p v-if="forkedFrom" class="post-editor__notice" role="alert" data-testid="editor-draft-forked">
      {{ t('editor.draftForked') }}
      <a :href="`/write?draft=${forkedFrom}`" target="_blank" rel="noopener" data-testid="editor-draft-other">
        {{ t('editor.draftForkedOpen') }}
      </a>
    </p>
    <div v-if="replyTo" class="post-editor__reply" data-testid="editor-reply-to">
      <p class="post-editor__reply-label">{{ t('replies.editorTarget') }}</p>
      <EmbeddedPostCard v-if="replyTo.card !== undefined" :card="replyTo.card" />
    </div>
    <!-- The co-author edits the title and the text; the settings stay the author's (E07-13, ADR-0232). -->
    <PostSettings
      v-if="!edit?.coAuthored"
      v-model:cover="cover"
      v-model:comments="comments"
      v-model:no-index="noIndex"
      :upload="uploadImage"
      :sources="coverSources"
    />
    <textarea
      ref="titleField"
      v-model="title"
      dir="auto"
      class="post-editor__title"
      rows="1"
      :placeholder="t('editor.title')"
      :aria-label="t('editor.title')"
      data-testid="editor-title"
      :aria-invalid="errors.title ? 'true' : undefined"
      :aria-describedby="errors.title ? titleErrorId : undefined"
      @keydown="onTitleKeydown"
      @input="onTitleInput"
    />
    <p v-if="errors.title" :id="titleErrorId" class="post-editor__error" data-testid="editor-title-error">
      {{ errors.title }}
    </p>
    <p
      v-if="blockErrors.length > 0"
      ref="bodyError"
      class="post-editor__error"
      tabindex="-1"
      role="alert"
      data-testid="editor-body-error"
    >
      {{ blockErrors.join(' ') }}
    </p>
    <BlockEditor
      ref="editor"
      v-model:document="document"
      :create-engine="createEngine"
      :upload-image="uploadImage"
      :video="video"
      :attachment="attachment"
    />

    <template #toolbar>
      <EditorKeyboardBar :editor="editor" />
    </template>
    <template #footer>
      <span
        v-if="autosave || editing"
        class="post-editor__save"
        role="status"
        :data-state="saveState"
        data-testid="editor-save-state"
        >{{ saveLabel }}</span
      >
      <UiButton
        v-if="autosave"
        variant="secondary"
        :disabled="empty"
        :loading="previewing"
        data-testid="editor-preview"
        @click="openPreview"
      >
        {{ t('editor.previewOpen') }}
      </UiButton>
      <UiButton
        :disabled="empty"
        :loading="publishing"
        :title="editing ? t('editor.saveHint') : t('editor.publishHint')"
        data-testid="editor-publish"
        @click="submit"
      >
        {{ editing ? t('editor.save') : t('editor.publish') }}
      </UiButton>
    </template>
  </EditorWindow>
  <EditorShortcuts v-model:open="shortcutsOpen" />
  <PostPreview
    v-if="previewed"
    v-model:open="previewOpen"
    :draft-id="previewed.id"
    :revision="previewed.revision"
  />
</template>

<style scoped>
.post-editor__topic-name {
  max-width: var(--size-menu);
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.post-editor__chevron {
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
}

.post-editor__topic {
  margin-right: auto;
}

.post-editor__reply {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin-bottom: var(--space-3);
}

.post-editor__reply-label {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.post-editor__title {
  display: block;
  width: 100%;
  margin: 0 0 var(--space-3);
  padding: 0;
  border: 0;
  background: transparent;
  color: var(--color-text);
  font: inherit;
  font-family: var(--font-family-reading);
  font-size: var(--font-size-2xl);
  font-weight: var(--font-weight-bold);
  line-height: var(--line-height-tight);
  resize: none;
  field-sizing: content;
}

.post-editor__title::placeholder {
  color: var(--color-muted);
}

.post-editor__title:focus-visible {
  outline: none;
}

.post-editor__error {
  margin: 0 0 var(--space-3);
  color: var(--color-danger);
  font-size: var(--font-size-sm);
}

.post-editor__save {
  margin-right: auto;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

/* The chosen topic's rules: plain text whose line breaks are the points; a long text scrolls in its own box. */
.post-editor__rules {
  margin: 0 0 var(--space-3);
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-text);
  font-size: var(--font-size-sm);
}

.post-editor__rules-title {
  cursor: pointer;
  font-weight: var(--font-weight-medium);
}

.post-editor__rules-text {
  max-height: calc(6 * var(--size-touch));
  margin: var(--space-2) 0 0;
  overflow-y: auto;
  white-space: pre-line;
  overflow-wrap: anywhere;
}

.post-editor__notice {
  margin: 0 0 var(--space-3);
  padding: var(--space-2) var(--space-3);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-text);
  font-size: var(--font-size-sm);
}

.post-editor__notice-actions {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-3);
  align-items: center;
  margin-top: var(--space-2);
}

.post-editor__error:focus-visible {
  outline: none;
}
</style>

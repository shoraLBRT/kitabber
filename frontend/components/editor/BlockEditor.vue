<script setup lang="ts">
// Block editor core (E05-01, ADR-0026): Editor.js behind the EditorEngine interface, the document in the schema
// format of ADR-0023 (v-model:document), and undo/redo across blocks by snapshots (editor/history.ts). Ctrl+Z (Cmd+Z)
// undoes, Ctrl+Shift+Z and Ctrl+Y redo; the keys are read by position, so they work in the Russian layout too.
// States of docs/ui/editor.md: loading (skeleton lines while the engine starts), empty (the placeholder), error
// (the engine failed to start: a message and "Повторить").
import { onBeforeUnmount, onMounted, ref } from 'vue'
import { toEditorData, toPostDocument, type PostDocument } from '../../editor/document'
import { createEditorJs, type CreateEngine, type EditorEngine, type InlineMark } from '../../editor/engine'
import { EditorHistory, type Snapshot } from '../../editor/history'
import { useToast } from '../../composables/useToast'
import EditorSuggestions from './EditorSuggestions.vue'
import EditorFormulaPanel from './EditorFormulaPanel.vue'
import type { ImageUpload } from '../../editor/image'
import type { VideoConfig } from '../../editor/video-processing'
import type { AttachmentToolConfig } from '../../editor/attachment'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    createEngine?: CreateEngine
    /** Milliseconds now, for the history's typing merge; tests pass their clock. */
    now?: () => number
    /** Uploads a picture of the «Фото» block (E05-06). */
    uploadImage?: (file: File) => Promise<ImageUpload>
    /** Uploads a video of the «Видео» block and follows its processing (E06-14). */
    video?: VideoConfig
    /** Uploads the file of an «Аудио» or «Файл» block (E05-18). */
    attachment?: AttachmentToolConfig
  }>(),
  {
    createEngine: createEditorJs,
    now: undefined,
    uploadImage: undefined,
    video: undefined,
    attachment: undefined,
  },
)

const document = defineModel<PostDocument>('document', { required: true })
const toast = useToast()

const state = ref<'loading' | 'ready' | 'error'>('loading')
const canUndo = ref(false)
const canRedo = ref(false)
// The history position, on the root as data-step: tests wait on it instead of on the timing of Editor.js.
const step = ref(0)
const holder = ref<HTMLElement>()
const root = ref<HTMLElement>()

let engine: EditorEngine | null = null
let history: EditorHistory | null = null
let applying = false
let disposed = false
// Changes, undo and redo run one after another: each reads the editor that the previous one left.
let queue: Promise<void> = Promise.resolve()

function enqueue(task: () => Promise<void>): Promise<void> {
  // A failed step must not stop the ones after it; engine errors after start are not expected (only known tools).
  queue = queue.then(task).catch(() => undefined)
  return queue
}

function syncFlags() {
  canUndo.value = history?.canUndo ?? false
  canRedo.value = history?.canRedo ?? false
  step.value = history?.position ?? 0
}

async function start() {
  state.value = 'loading'
  engine?.destroy()
  engine = null
  if (holder.value) holder.value.replaceChildren()
  try {
    const started = await props.createEngine({
      holder: holder.value!,
      data: toEditorData(document.value),
      placeholder: t('editor.placeholder'),
      onChange: () => void enqueue(capture),
      // The literal text of a markdown shortcut is a step of its own before the shortcut changes it (ADR-0161).
      beforeShortcut: seal,
      uploadImage: props.uploadImage,
      video: props.video,
      attachment: props.attachment,
      onRefused: (message) => toast.show(message, { tone: 'error' }),
    })
    if (disposed) {
      started.destroy()
      return
    }
    engine = started
    // The first step is what the engine shows, e.g. the empty paragraph Editor.js puts into an empty document, so
    // undoing to the start renders exactly that and its echo is not a new step.
    const initial = toPostDocument(await started.save())
    history = new EditorHistory({ document: initial, caret: null }, { now: props.now })
    document.value = initial
    syncFlags()
    state.value = 'ready'
  } catch {
    state.value = 'error'
  }
}

/** Reads the editor into the document and records a history step if it changed. */
async function capture() {
  if (!engine || !history || applying) return
  const next = toPostDocument(await engine.save())
  if (history.record({ document: next, caret: engine.caret() })) document.value = next
  syncFlags()
}

/** Records what the editor holds now and ends the step: the next change is a step of its own. */
function seal(): Promise<void> {
  return enqueue(async () => {
    await capture()
    history?.seal()
  })
}

async function apply(snapshot: Snapshot) {
  if (!engine) return
  applying = true
  try {
    await engine.render(toEditorData(snapshot.document))
    // Rendering replaces the blocks and drops the focus; without a recorded caret it goes to the first block, so
    // the next Ctrl+Z or Ctrl+Shift+Z still reaches the editor.
    engine.setCaret(snapshot.caret ?? { block: 0, offset: 0 })
    document.value = snapshot.document
  } finally {
    applying = false
  }
}

/** Undoes the last step; a change not yet reported by the engine is recorded first, so it is not lost. */
function undo(): Promise<void> {
  return enqueue(async () => {
    await capture()
    const snapshot = history?.undo()
    if (snapshot) await apply(snapshot)
    syncFlags()
  })
}

function redo(): Promise<void> {
  return enqueue(async () => {
    await capture()
    const snapshot = history?.redo()
    if (snapshot) await apply(snapshot)
    syncFlags()
  })
}

// The shortcuts are read on the document, not only inside the blocks: undo and redo re-render the blocks, and a key
// pressed while that runs reaches the page body. They count when the focus is in the editor's dialog (or in the
// editor), or nowhere in particular (the body).
function onKeydown(event: KeyboardEvent) {
  if (!(event.ctrlKey || event.metaKey) || event.altKey || !root.value) return
  const isUndo = event.code === 'KeyZ' && !event.shiftKey
  const isRedo = (event.code === 'KeyZ' && event.shiftKey) || (event.code === 'KeyY' && !event.shiftKey)
  if (!isUndo && !isRedo) return
  const scope = root.value.closest('[role="dialog"]') ?? root.value
  const target = event.target instanceof Node ? event.target : null
  if (target !== window.document.body && !(target && scope.contains(target))) return
  // A field of the dialog outside the blocks (the post's title) keeps its own undo.
  if (target instanceof Element && target.closest('input, textarea') && !root.value.contains(target)) return
  // So does the field of a formula in the line: its text is not in the document until it is done.
  if (target instanceof Element && target.closest('.formula-panel')) return
  event.preventDefault()
  event.stopPropagation()
  void (isUndo ? undo() : redo())
}

onMounted(() => {
  window.document.addEventListener('keydown', onKeydown, true)
  void start()
})

onBeforeUnmount(() => {
  window.document.removeEventListener('keydown', onKeydown, true)
  disposed = true
  engine?.destroy()
  engine = null
})

/** Reads the editor into the document now, not when Editor.js next reports a change: before publishing. */
function flush(): Promise<void> {
  return enqueue(capture)
}

// The phone's panel above the keyboard (E05-10, ADR-0047): the block menu and bold or italic on the selection. The
// panel cancels the press so its buttons do not take the focus; should a browser move the focus anyway, the selection
// kept when the press began is put back into the text before the tool runs, and the keyboard stays.
let kept: Range | null = null

/** Keeps the selection in the blocks as it is when a button of the panel is pressed. */
function keepSelection() {
  const selection = window.getSelection()
  const range = selection && selection.rangeCount > 0 ? selection.getRangeAt(0) : null
  kept = range && holder.value?.contains(range.startContainer) ? range.cloneRange() : null
}

function restoreSelection() {
  const active = window.document.activeElement
  if (!kept || (active && holder.value?.contains(active))) return
  const start = kept.startContainer
  const input = (start instanceof Element ? start : start.parentElement)?.closest<HTMLElement>(
    '[contenteditable="true"]',
  )
  if (!input?.isConnected) return
  input.focus({ preventScroll: true })
  const selection = window.getSelection()
  selection?.removeAllRanges()
  selection?.addRange(kept)
}

function openBlockMenu() {
  restoreSelection()
  engine?.openBlockMenu()
}

function format(mark: InlineMark) {
  restoreSelection()
  engine?.format(mark)
}

function addImage(file: File) {
  restoreSelection()
  engine?.addImage(file)
}

defineExpose({ undo, redo, flush, keepSelection, openBlockMenu, format, addImage, canUndo, canRedo, state })
</script>

<template>
  <div ref="root" class="block-editor" :data-state="state" :data-step="step" data-testid="block-editor">
    <div v-if="state === 'loading'" class="block-editor__skeleton" aria-hidden="true">
      <span v-for="line in 3" :key="line" class="block-editor__line" />
    </div>
    <p v-if="state === 'loading'" class="block-editor__sr" role="status">{{ t('editor.loading') }}</p>
    <div v-if="state === 'error'" class="block-editor__error" role="alert">
      <p class="block-editor__error-text">{{ t('editor.failed') }}</p>
      <button type="button" class="block-editor__retry" @click="start">{{ t('common.retry') }}</button>
    </div>
    <div
      v-show="state === 'ready'"
      ref="holder"
      class="block-editor__holder"
      data-testid="block-editor-holder"
    />
    <EditorSuggestions v-if="state === 'ready'" :holder="holder" />
    <EditorFormulaPanel v-if="state === 'ready'" :holder="holder" @open="seal" />
  </div>
</template>

<style scoped>
.block-editor {
  /* The field of a formula in the line is placed over the text (EditorFormulaPanel.vue). */
  position: relative;
  font-size: var(--font-size-reading);
  line-height: var(--line-height-reading);
}

/* The text is typed in the font it is read in (E02-09, ADR-0230); the menus and the toolbars keep the interface's. */
.block-editor :deep(.ce-paragraph),
.block-editor :deep(.ce-header),
.block-editor :deep(.cdx-list),
.block-editor :deep(.cdx-quote),
.block-editor :deep(.ce-note) {
  font-family: var(--font-family-reading);
}

.block-editor__holder {
  min-height: var(--space-12);
}

.block-editor__skeleton {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  padding-block: var(--space-2);
}

.block-editor__line {
  height: var(--space-4);
  border-radius: var(--radius-sm);
  background: var(--color-surface-subtle);
}

.block-editor__line:last-child {
  width: 60%;
}

.block-editor__sr {
  position: absolute;
  width: var(--size-border);
  height: var(--size-border);
  overflow: hidden;
  clip-path: inset(50%);
  white-space: nowrap;
}

/* The floating panel of the text block (E05-02): placed above the selection by the engine (data-placement); its link
   field opens upwards when it fits there (data-actions), so it does not cover the selected line. */
.block-editor
  :deep(.ce-inline-toolbar[data-actions='top'] .ce-popover--nested-level-1 .ce-popover__container) {
  top: auto;
  bottom: var(--space-1);
}

/* Heading blocks (E05-03): sizes of the reader page (docs/ui/post.md), the placeholder while empty. */
.block-editor :deep(.ce-header) {
  margin: 0;
  padding-block: var(--space-2);
  font-weight: var(--font-weight-bold);
  line-height: var(--line-height-tight);
  outline: none;
}

.block-editor :deep(h2.ce-header) {
  font-size: var(--font-size-2xl);
}

.block-editor :deep(h3.ce-header) {
  font-size: var(--font-size-xl);
}

.block-editor :deep(.ce-header:empty::before) {
  content: attr(data-placeholder);
  color: var(--color-muted);
}

/* List blocks (E05-04): items are flat elements with data-level; a nested item is indented one step and numbered on
   its own under its parent (1, 2 and a, b), as on the reader page. */
.block-editor :deep(.cdx-list) {
  margin: 0;
  padding-block: var(--space-1);
  padding-inline-start: var(--space-6);
  counter-reset: list-item-top;
}

.block-editor :deep(.cdx-list__item) {
  padding-block: var(--space-1);
  outline: none;
}

.block-editor :deep(.cdx-list__item[data-level='0']) {
  counter-increment: list-item-top;
  counter-reset: list-item-nested;
}

.block-editor :deep(.cdx-list__item[data-level='1']) {
  margin-inline-start: var(--space-6);
  counter-increment: list-item-nested;
}

.block-editor :deep(.cdx-list--unordered > .cdx-list__item[data-level='1']) {
  list-style-type: circle;
}

.block-editor :deep(.cdx-list--ordered > .cdx-list__item[data-level='0']::marker) {
  content: counter(list-item-top) '. ';
}

.block-editor :deep(.cdx-list--ordered > .cdx-list__item[data-level='1']::marker) {
  content: counter(list-item-nested, lower-alpha) '. ';
}

.block-editor :deep(.cdx-list__item:empty::before) {
  content: attr(data-placeholder);
  color: var(--color-muted);
}

/* Quote block (E05-05): a line on the start side, the caption under the text in a smaller muted type. */
.block-editor :deep(.cdx-quote) {
  margin: 0;
  padding-block: var(--space-2);
  padding-inline-start: var(--space-4);
  border-inline-start: var(--space-1) solid var(--color-border);
}

.block-editor :deep(.cdx-quote__text),
.block-editor :deep(.cdx-quote__caption) {
  outline: none;
}

.block-editor :deep(.cdx-quote__caption) {
  padding-block-start: var(--space-1);
  font-size: var(--font-size-sm);
  color: var(--color-muted);
}

.block-editor :deep(.cdx-quote__text:empty::before),
.block-editor :deep(.cdx-quote__caption:empty::before) {
  content: attr(data-placeholder);
  color: var(--color-muted);
}

/* Delimiter block (E05-05): three dots drawn by styles, the element itself stays empty (delimiter.ts). */
.block-editor :deep(.ce-delimiter) {
  padding-block: var(--space-4);
  text-align: center;
  line-height: var(--line-height-tight);
  cursor: default;
}

.block-editor :deep(.ce-delimiter::before) {
  content: '* * *';
  letter-spacing: var(--space-2);
  color: var(--color-muted);
}

/* Image block (E05-06, editor/image.ts): the picture at the column's width, the state under it, the caption below.
   The video block (E06-14, editor/video.ts) is drawn alike: the poster, the progress or the failure, the caption. */
.block-editor :deep(.ce-image),
.block-editor :deep(.ce-video),
.block-editor :deep(.ce-attachment),
.block-editor :deep(.ce-embed),
.block-editor :deep(.ce-embedded-post) {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding-block: var(--space-2);
}

.block-editor :deep(.ce-image__picture) {
  width: 100%;
  height: auto;
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-image[data-state='uploading'] .ce-image__picture) {
  opacity: 0.5;
}

.block-editor :deep(.ce-video__poster) {
  width: 100%;
  height: auto;
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  object-fit: contain;
}

.block-editor :deep(.ce-video[data-state='processing'] .ce-video__status) {
  flex-direction: column;
  align-items: stretch;
  padding: var(--space-6) var(--space-4);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-video__bar) {
  width: 100%;
  accent-color: var(--color-accent);
}

.block-editor :deep(.ce-image[data-state='empty']),
.block-editor :deep(.ce-attachment[data-state='empty']),
.block-editor :deep(.ce-video[data-state='empty']) {
  align-items: center;
  padding: var(--space-6);
  border: var(--size-border) dashed var(--color-border);
  border-radius: var(--radius-md);
}

.block-editor :deep(.ce-image__status),
.block-editor :deep(.ce-video__status),
.block-editor :deep(.ce-attachment__status),
.block-editor :deep(.ce-embed__status) {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-image[data-state='error'] .ce-image__status),
.block-editor :deep(.ce-video[data-state='error'] .ce-video__status),
.block-editor :deep(.ce-attachment[data-state='error'] .ce-attachment__status),
.block-editor :deep(.ce-embed[data-state='error'] .ce-embed__status) {
  color: var(--color-danger);
}

.block-editor :deep(.ce-image__spinner) {
  width: var(--space-4);
  height: var(--space-4);
  border: calc(var(--size-border) * 2) solid var(--color-border);
  border-top-color: var(--color-accent);
  border-radius: 50%;
  animation: ce-image-spin 0.8s linear infinite;
}

@keyframes ce-image-spin {
  to {
    transform: rotate(360deg);
  }
}

@media (prefers-reduced-motion: reduce) {
  .block-editor :deep(.ce-image__spinner) {
    animation: none;
  }
}

.block-editor :deep(.ce-image__actions),
.block-editor :deep(.ce-attachment__actions),
.block-editor :deep(.ce-video__actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.block-editor :deep(.ce-image__button) {
  min-height: var(--size-touch);
  padding-inline: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.block-editor :deep(.ce-image__caption),
.block-editor :deep(.ce-video__caption),
.block-editor :deep(.ce-attachment__caption),
.block-editor :deep(.ce-embed__caption) {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-align: center;
  outline: none;
}

.block-editor :deep(.ce-image__caption:empty::before),
.block-editor :deep(.ce-video__caption:empty::before),
.block-editor :deep(.ce-attachment__caption:empty::before),
.block-editor :deep(.ce-embed__caption:empty::before),
.block-editor :deep(.ce-gallery__caption:empty::before) {
  content: attr(data-placeholder);
  color: var(--color-muted);
  opacity: 0.6;
}

/* Audio and file blocks (E05-18, editor/attachment.ts): the browser's player at the column's width; the file as the
   post page shows it, its type's badge, its name and its size. */
.block-editor :deep(.ce-audio__player) {
  width: 100%;
  min-height: var(--size-touch);
}

.block-editor :deep(.ce-file .ce-attachment__body) {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-1) var(--space-3);
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-file__type) {
  display: grid;
  place-items: center;
  width: var(--size-touch);
  height: var(--size-touch);
  border-radius: var(--radius-sm);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font-size: var(--font-size-xs);
  font-weight: var(--font-weight-bold);
}

.block-editor :deep(.ce-file__name) {
  flex: 1;
  min-width: 0;
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
}

.block-editor :deep(.ce-file__size) {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

/* Embed block (E05-14, editor/embed.ts): the link field, then the service and the title in a box of the site's own
   (the editor never loads the service's player), the state and the caption. */
.block-editor :deep(.ce-embed__form) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.block-editor :deep(.ce-embed__input) {
  flex: 1 1 calc(var(--space-16) * 4);
  min-width: 0;
  min-height: var(--size-touch);
  padding-inline: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.block-editor :deep(.ce-embed__preview),
.block-editor :deep(.ce-embedded-post__card) {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding: var(--space-4);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  overflow-wrap: anywhere;
}

.block-editor :deep(.ce-embed__service) {
  font-weight: var(--font-weight-medium);
}

.block-editor :deep(.ce-embed__actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.block-editor :deep(.ce-embed [hidden]) {
  display: none;
}

/* Link card block (E05-13, editor/link-card.ts): the link field of the embed, then the card as the post page draws it —
   the picture the server copied, the site, the title and the description — or the plain address. */
.block-editor :deep(.ce-link-card__card) {
  display: flex;
  flex-direction: column;
  overflow: hidden;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
}

.block-editor :deep(.ce-link-card__image) {
  width: 100%;
  aspect-ratio: 1200 / 630;
  object-fit: cover;
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-link-card__text) {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding: var(--space-3) var(--space-4);
  overflow-wrap: anywhere;
}

.block-editor :deep(.ce-link-card__description) {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-link-card__url) {
  overflow-wrap: anywhere;
  color: var(--color-accent);
}

/* Gallery block (E05-12, editor/gallery.ts): rows of square tiles by count, as on the post page; each tile has its
   state over the picture and the buttons to move it earlier, later or remove it under it. */
.block-editor :deep(.ce-gallery) {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding-block: var(--space-2);
}

.block-editor :deep(.ce-gallery[data-state='empty']) {
  align-items: center;
  padding: var(--space-6);
  border: var(--size-border) dashed var(--color-border);
  border-radius: var(--radius-md);
}

.block-editor :deep(.ce-gallery__grid) {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
}

.block-editor :deep(.ce-gallery__row) {
  display: grid;
  grid-template-columns: minmax(0, 1fr);
  gap: var(--space-1);
}

.block-editor :deep(.ce-gallery__row[data-size='2']) {
  grid-template-columns: repeat(2, minmax(0, 1fr));
}

.block-editor :deep(.ce-gallery__row[data-size='3']) {
  grid-template-columns: repeat(3, minmax(0, 1fr));
}

.block-editor :deep(.ce-gallery__item) {
  position: relative;
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.block-editor :deep(.ce-gallery__picture) {
  display: block;
  width: 100%;
  height: auto;
  aspect-ratio: 1;
  object-fit: cover;
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-gallery__item[data-state='uploading'] .ce-gallery__picture) {
  opacity: 0.5;
}

.block-editor :deep(.ce-gallery__status) {
  position: absolute;
  inset-inline: var(--space-1);
  inset-block-start: var(--space-1);
  display: flex;
  justify-content: center;
  margin: 0;
  padding: var(--space-1);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  font-size: var(--font-size-xs);
}

.block-editor :deep(.ce-gallery__item[data-state='error'] .ce-gallery__status) {
  color: var(--color-danger);
}

.block-editor :deep(.ce-gallery__tools) {
  display: flex;
  flex-wrap: wrap;
  justify-content: center;
  gap: var(--space-1);
}

.block-editor :deep(.ce-gallery__tool) {
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.block-editor :deep(.ce-gallery__tool:disabled) {
  opacity: 0.4;
  cursor: default;
}

.block-editor :deep(.ce-gallery__notice) {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-gallery__actions) {
  display: flex;
  justify-content: center;
}

.block-editor :deep(.ce-gallery__caption) {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-align: center;
  outline: none;
}

/* Moving blocks (E05-07, editor/move.ts): «⋮⋮» is the drag handle, so a finger on it drags instead of scrolling; the
   dragged block fades and a line in the accent colour shows where it lands. */
.block-editor :deep(.ce-toolbar__settings-btn) {
  cursor: grab;
  touch-action: none;
}

.block-editor :deep(.ce-block--dragging) {
  opacity: 0.4;
}

.block-editor :deep(.ce-block[data-drop='before']) {
  box-shadow: inset 0 var(--size-focus-ring) 0 var(--color-accent);
}

.block-editor :deep(.ce-block[data-drop='after']) {
  box-shadow: inset 0 calc(-1 * var(--size-focus-ring)) 0 var(--color-accent);
}

/* Files dragged over the editor (E05-11, editor/files.ts): the editor is the drop zone, and the line of the block move
   above shows where the files land. */
.block-editor__holder[data-file-drop='true'] {
  outline: var(--size-focus-ring) dashed var(--color-accent);
  outline-offset: var(--space-2);
  border-radius: var(--radius-md);
}

/* The block menu with its search (E05-07): on a phone Editor.js shows it fixed at the bottom; here it is a bottom
   sheet like UiSheet — the full width, rounded top corners, the overlay of the app, above the home indicator. Only
   the menu «+»: the other menus stay as Editor.js draws them. Its 650 px breakpoint is Editor.js's own. */
@media (max-width: 650px) {
  .block-editor :deep(.ce-toolbox .ce-popover .ce-popover__container) {
    inset: auto 0 0;
    width: auto;
    min-width: 0;
    max-width: none;
    max-height: 70vh;
    padding: var(--space-2) var(--space-3) calc(var(--space-3) + env(safe-area-inset-bottom));
    border-radius: var(--radius-lg) var(--radius-lg) 0 0;
    background: var(--color-surface);
  }

  .block-editor :deep(.ce-toolbox .ce-popover__overlay) {
    background: var(--color-overlay);
    opacity: 1;
  }

  .block-editor :deep(.ce-toolbox .ce-popover-item) {
    min-height: var(--size-touch);
  }

  /* The search the sheet gets from editor/menu.ts, with the field of Editor.js's desktop menu. */
  .block-editor :deep(.block-menu-search) {
    align-items: center;
    min-height: var(--size-touch);
    margin-block-end: var(--space-2);
    padding-inline: var(--space-2);
    border-radius: var(--radius-md);
    background: var(--color-surface-subtle);
    color: var(--color-muted);
  }

  .block-editor :deep(.block-menu-search .cdx-search-field__input) {
    font-size: var(--font-size-md);
    color: var(--color-text);
  }
}

.block-editor :deep(.ce-block mark) {
  background: color-mix(in srgb, var(--color-warning) 30%, transparent);
  color: inherit;
}

.block-editor :deep(.link-tool__error) {
  margin: var(--space-1) 0 0;
  color: var(--color-danger);
  font-size: var(--font-size-xs);
  line-height: var(--line-height-tight);
  white-space: normal;
}

.block-editor__error {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-3);
  color: var(--color-danger);
}

.block-editor__error-text {
  margin: 0;
}

.block-editor__retry {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

/* Code block (E05-15, editor/code.ts): the language picker over a monospace field in the box of the post page's code
   (components/post/CodeBlock.vue); long lines scroll inside the field, a tab is four spaces wide. */
.block-editor :deep(.ce-code) {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-code__language) {
  align-self: flex-start;
  max-width: 100%;
  min-height: var(--size-touch);
  padding-inline: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-code__input) {
  box-sizing: border-box;
  width: 100%;
  min-width: 0;
  margin: 0;
  padding: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  color: var(--color-text);
  font-family: var(--font-family-mono);
  /* Not smaller than the body text: a phone zooms into a smaller field on focus. */
  font-size: var(--font-size-md);
  line-height: var(--line-height-normal);
  white-space: pre;
  overflow-x: auto;
  overflow-y: hidden;
  tab-size: 4;
  resize: none;
}

.block-editor :deep(.ce-code__language:focus-visible),
.block-editor :deep(.ce-code__input:focus-visible) {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

/* Poll block (E05-16, editor/poll.ts): the question and the options as plain fields in the box of the post page's poll
   (components/post/PollBlock.vue), each option with its cross, then «Добавить вариант» and the two settings. */
.block-editor :deep(.ce-poll) {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-poll__options) {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  padding: 0;
  list-style: none;
}

.block-editor :deep(.ce-poll__item) {
  display: flex;
  gap: var(--space-1);
}

.block-editor :deep(.ce-poll__question),
.block-editor :deep(.ce-poll__option) {
  box-sizing: border-box;
  flex: 1;
  width: 100%;
  min-width: 0;
  min-height: var(--size-touch);
  padding-inline: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  /* Not smaller than the body text: a phone zooms into a smaller field on focus. */
  font-size: var(--font-size-md);
}

.block-editor :deep(.ce-poll__question) {
  font-weight: var(--font-weight-medium);
}

.block-editor :deep(.ce-poll__remove),
.block-editor :deep(.ce-poll__add) {
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  padding-inline: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.block-editor :deep(.ce-poll__add) {
  align-self: flex-start;
}

.block-editor :deep(.ce-poll__remove:disabled),
.block-editor :deep(.ce-poll__add:disabled) {
  color: var(--color-muted);
  cursor: default;
}

.block-editor :deep(.ce-poll__settings) {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
}

.block-editor :deep(.ce-poll__setting) {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-poll__hint) {
  margin: 0;
  font-size: var(--font-size-sm);
  color: var(--color-muted);
}

.block-editor :deep(.ce-poll__question:focus-visible),
.block-editor :deep(.ce-poll__option:focus-visible),
.block-editor :deep(.ce-poll__remove:focus-visible),
.block-editor :deep(.ce-poll__add:focus-visible) {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

/* Callout, warning and spoiler blocks (E05-17, editor/note.ts): the boxes of the post page (components/post/NoteBlock.vue),
   the icon before one text field; the spoiler's text is shown in the editor, its box is dashed. */
.block-editor :deep(.ce-note) {
  display: flex;
  gap: var(--space-3);
  align-items: flex-start;
  padding: var(--space-3) var(--space-4);
  border-inline-start: var(--space-1) solid var(--color-accent);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-note--warning) {
  border-inline-start-color: var(--color-warning);
}

.block-editor :deep(.ce-note--spoiler) {
  border: var(--size-border) dashed var(--color-border-strong);
}

.block-editor :deep(.ce-note__icon) {
  display: flex;
  flex: none;
  color: var(--color-accent);
}

.block-editor :deep(.ce-note--warning .ce-note__icon) {
  color: var(--color-warning);
}

.block-editor :deep(.ce-note--spoiler .ce-note__icon) {
  color: var(--color-muted);
}

.block-editor :deep(.ce-note__text) {
  flex: 1;
  min-width: 0;
  outline: none;
  overflow-wrap: anywhere;
}

.block-editor :deep(.ce-note__text:empty::before) {
  content: attr(data-placeholder);
  color: var(--color-muted);
}

/* Person and number blocks (E05-19, editor/person.ts): the post page's card and big number (components/post/PersonBlock.vue,
   NumberBlock.vue) with their fields; the name, the value and the caption wrap at 390 px and never widen the page. */
.block-editor :deep(.ce-person) {
  display: flex;
  gap: var(--space-4);
  align-items: flex-start;
  padding: var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}

.block-editor :deep(.ce-person__photo) {
  position: relative;
  display: flex;
  flex: none;
  align-items: center;
  justify-content: center;
  width: var(--space-16);
  height: var(--space-16);
  overflow: hidden;
  border-radius: var(--radius-full);
  background: var(--color-surface-subtle);
  color: var(--color-muted);
}

.block-editor :deep(.ce-person__picture) {
  position: absolute;
  inset: 0;
  width: 100%;
  height: 100%;
  object-fit: cover;
}

.block-editor :deep(.ce-person__picture[hidden]) {
  display: none;
}

.block-editor :deep(.ce-person[data-state='uploading'] .ce-person__picture) {
  opacity: 0.5;
}

.block-editor :deep(.ce-person__body) {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.block-editor :deep(.ce-person__field),
.block-editor :deep(.ce-number__field) {
  width: 100%;
  min-width: 0;
  padding: 0;
  border: 0;
  background: none;
  color: var(--color-text);
  font: inherit;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
  line-height: var(--line-height-tight);
  outline: none;
}

.block-editor :deep(.ce-number__field) {
  color: var(--color-accent);
  font-size: var(--font-size-3xl);
  letter-spacing: var(--letter-spacing-tight);
}

.block-editor :deep(.ce-person__field::placeholder),
.block-editor :deep(.ce-number__field::placeholder) {
  color: var(--color-muted);
}

.block-editor :deep(.ce-person__caption),
.block-editor :deep(.ce-number__caption) {
  color: var(--color-muted);
  outline: none;
  overflow-wrap: anywhere;
}

.block-editor :deep(.ce-person__caption:empty::before),
.block-editor :deep(.ce-number__caption:empty::before) {
  content: attr(data-placeholder);
  color: var(--color-muted);
  opacity: 0.6;
}

.block-editor :deep(.ce-person__actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  margin-top: var(--space-2);
}

.block-editor :deep(.ce-person__actions[hidden]),
.block-editor :deep(.ce-person__button[hidden]),
.block-editor :deep(.ce-person__status[hidden]) {
  display: none;
}

.block-editor :deep(.ce-person__button) {
  min-height: var(--size-touch);
  padding-inline: var(--space-3);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  font-size: var(--font-size-sm);
  cursor: pointer;
}

.block-editor :deep(.ce-person__status) {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-person__status[role='alert']) {
  color: var(--color-danger);
}

.block-editor :deep(.ce-number) {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding-inline-start: var(--space-4);
  border-inline-start: var(--space-1) solid var(--color-accent);
}

/* Table block (E05-28, editor/table.ts): the cells of the post page's table (components/post/TableBlock.vue) as text
   fields, scrolling sideways inside the block so a wide table never widens the page at 390 px; the heading row is
   bold on the subtle surface; the buttons for rows and columns and the heading switch are under the table. */
.block-editor :deep(.ce-table) {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  min-width: 0;
}

.block-editor :deep(.ce-table__scroll) {
  min-width: 0;
  max-width: 100%;
  overflow-x: auto;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
}

.block-editor :deep(.ce-table__table) {
  width: 100%;
  border-collapse: collapse;
}

.block-editor :deep(.ce-table__cell) {
  min-width: calc(var(--size-touch) * 2);
  max-width: calc(var(--size-touch) * 7);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  vertical-align: top;
  outline: none;
  overflow-wrap: break-word;
}

.block-editor :deep(.ce-table__cell:focus-visible) {
  box-shadow: inset 0 0 0 var(--size-focus-ring) var(--color-focus);
}

.block-editor :deep(.ce-table__table--headings tr:first-child > .ce-table__cell) {
  background: var(--color-surface-subtle);
  font-weight: var(--font-weight-medium);
}

.block-editor :deep(.ce-table__actions) {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-1);
  align-items: center;
}

.block-editor :deep(.ce-table__button) {
  min-height: var(--size-touch);
  padding-inline: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  font-size: var(--font-size-sm);
  cursor: pointer;
}

.block-editor :deep(.ce-table__button:disabled) {
  color: var(--color-muted);
  cursor: default;
}

.block-editor :deep(.ce-table__button:focus-visible) {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

.block-editor :deep(.ce-table__setting) {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-table__hint) {
  margin: 0;
  font-size: var(--font-size-sm);
  color: var(--color-muted);
}

/* Formula block (E05-26, editor/formula.ts): the LaTeX field over its live preview, drawn as on the post page
   (components/post/FormulaBlock.vue); a wide formula scrolls inside the preview, an error is under it. */
.block-editor :deep(.ce-formula) {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.block-editor :deep(.ce-formula__input) {
  box-sizing: border-box;
  width: 100%;
  min-width: 0;
  margin: 0;
  padding: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-sm);
  background: var(--color-surface);
  color: var(--color-text);
  font-family: var(--font-family-mono);
  /* Not smaller than the body text: a phone zooms into a smaller field on focus. */
  font-size: var(--font-size-md);
  line-height: var(--line-height-normal);
  resize: none;
}

.block-editor :deep(.ce-formula__input:focus-visible) {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

.block-editor :deep(.ce-formula__input[aria-invalid='true']) {
  border-color: var(--color-danger);
}

.block-editor :deep(.ce-formula__preview) {
  min-width: 0;
  overflow-x: auto;
  font-size: var(--font-size-lg);
}

.block-editor :deep(.ce-formula__preview[data-state='empty']) {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-formula__preview[data-state='stale']) {
  opacity: 0.5;
}

.block-editor :deep(.ce-formula__error) {
  margin: 0;
  color: var(--color-danger);
  font-size: var(--font-size-sm);
  overflow-wrap: anywhere;
}

/* A formula in the line (E05-26b, editor/inline-formula.ts, ADR-0151): one unit of the text, drawn as readers see it; a
   press opens its field (EditorFormulaPanel.vue). In error it shows its source. */
.block-editor :deep(span[data-formula]) {
  border-radius: var(--radius-sm);
  background: var(--color-surface-subtle);
  cursor: pointer;
}

.block-editor :deep(span[data-formula][data-state='error']) {
  color: var(--color-danger);
  font-family: var(--font-family-mono);
  overflow-wrap: anywhere;
}

/* Footnotes (E05-27, editor/footnotes.ts, ADR-0152): a marker shows its number by a counter of the markers in reading
   order, never as text the author could edit; the «Источники» block lists the entries with their numbers. */
.block-editor :deep(.codex-editor__redactor) {
  counter-reset: footnote;
}

.block-editor :deep(sup[data-footnote]) {
  color: var(--color-accent);
  font-weight: var(--font-weight-bold);
  user-select: none;
}

.block-editor :deep(sup[data-footnote])::after {
  counter-increment: footnote;
  content: '[' counter(footnote) ']';
}

.block-editor :deep(.ce-footnotes) {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding-top: var(--space-3);
  border-top: var(--size-border) solid var(--color-border);
  font-size: var(--font-size-sm);
}

.block-editor :deep(.ce-footnotes__title) {
  font-weight: var(--font-weight-bold);
}

.block-editor :deep(.ce-footnotes__list) {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  margin: 0;
  padding: 0;
  list-style: none;
}

.block-editor :deep(.ce-footnotes__item) {
  display: flex;
  gap: var(--space-2);
  align-items: flex-start;
}

.block-editor :deep(.ce-footnotes__number) {
  flex: none;
  min-width: var(--space-5);
  color: var(--color-muted);
  font-variant-numeric: tabular-nums;
}

.block-editor :deep(.ce-footnotes__body) {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.block-editor :deep(.ce-footnotes__text) {
  outline: none;
  overflow-wrap: anywhere;
}

.block-editor :deep(.ce-footnotes__text:empty::before) {
  content: attr(data-placeholder);
  color: var(--color-muted);
}

.block-editor :deep(.ce-footnotes__url) {
  width: 100%;
  min-height: var(--size-touch);
  padding: 0 var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.block-editor :deep(.ce-footnotes__error) {
  color: var(--color-danger);
}

.block-editor :deep(.ce-footnotes__error:empty),
.block-editor :deep(.ce-footnotes__unused) {
  display: none;
}

.block-editor :deep(.ce-footnotes__item--unused .ce-footnotes__unused) {
  display: block;
  color: var(--color-muted);
}

.block-editor :deep(.ce-footnotes__remove) {
  flex: none;
  min-width: var(--size-touch);
  min-height: var(--size-touch);
  border: none;
  background: none;
  color: var(--color-muted);
  font-size: var(--font-size-lg);
  cursor: pointer;
}

.block-editor :deep(.ce-footnotes__text:focus-visible),
.block-editor :deep(.ce-footnotes__url:focus-visible),
.block-editor :deep(.ce-footnotes__remove:focus-visible) {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}
</style>

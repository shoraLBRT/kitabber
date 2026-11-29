<script setup lang="ts">
// The suggestion of mentions and hashtags in the editor (E05-21, ADR-0148, docs/ui/editor.md). `@` or `#` and the
// start of a word right before the caret open a list under the caret once typing pauses (`delay`, 250 ms): personal
// blogs by name or nickname after `@`, the tags of published posts after `#`. ↑ and ↓ move through it, Enter or Tab
// picks, Esc closes; a tap or a click picks too, and the caret stays in the text. A picked blog becomes a mention that
// holds the blog's id (`<a data-mention>`), a picked tag the text `#тег`. On a phone the list takes the screen's width.
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import { suggestionsApi, type Suggestion, type SuggestionsApi } from '../../api/editor-suggestions'
import { triggerIn, type Trigger } from '../../editor/mentions'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    /** The editor's holder: the text blocks inside it are watched. */
    holder?: HTMLElement
    api?: SuggestionsApi
    /** Milliseconds of quiet typing before the suggestion asks. */
    delay?: number
  }>(),
  { holder: undefined, api: undefined, delay: 250 },
)

const source = props.api ?? suggestionsApi()
const listId = `editor-suggestions-${Math.random().toString(36).slice(2, 10)}`

/** Where the asking text is: its text node and the sign's place in it. */
interface Place extends Trigger {
  node: Text
}

const place = ref<Place | null>(null)
const status = ref<'loading' | 'found' | 'empty' | 'error'>('loading')
const items = ref<Suggestion[]>([])
const active = ref(0)
// Under the caret; on a phone (as wide as the screen, by CSS) only the height is set.
const position = ref<{ top: string; left?: string }>({ top: '0px' })
const open = computed(() => place.value !== null)

let timer: ReturnType<typeof setTimeout> | undefined
let asked = 0

function close() {
  clearTimeout(timer)
  asked++
  place.value = null
  items.value = []
}

/** The trigger before the caret, when the caret is in a text node of the editor and not inside a link. */
function currentPlace(): Place | null {
  const selection = window.getSelection()
  if (!props.holder || !selection || !selection.isCollapsed || selection.rangeCount === 0) return null
  const node = selection.anchorNode
  if (!(node instanceof Text) || !props.holder.contains(node)) return null
  if (node.parentElement?.closest('a, [contenteditable="false"]')) return null
  const trigger = triggerIn(node.data, selection.anchorOffset)
  return trigger ? { ...trigger, node } : null
}

function placeUnderCaret() {
  const selection = window.getSelection()
  if (!selection || selection.rangeCount === 0) return
  const rect = selection.getRangeAt(0).getBoundingClientRect()
  const wide = window.matchMedia?.('(max-width: 639px)').matches ?? false
  // The list is 320 px wide (--size-aside) and keeps 16 px from the screen's edges.
  const left = Math.max(16, Math.min(Math.round(rect.left), window.innerWidth - 336))
  position.value = { top: `${Math.round(rect.bottom) + 4}px`, ...(wide ? {} : { left: `${left}px` }) }
}

async function ask(found: Place) {
  const id = ++asked
  status.value = 'loading'
  const result = found.kind === 'blog' ? await source.blogs(found.query) : await source.tags(found.query)
  if (id !== asked) return
  items.value = result ?? []
  active.value = 0
  status.value = result === null ? 'error' : result.length === 0 ? 'empty' : 'found'
}

function onInput() {
  const found = currentPlace()
  if (!found) {
    if (open.value) close()
    return
  }
  const same = place.value && place.value.kind === found.kind && place.value.query === found.query
  place.value = found
  placeUnderCaret()
  if (same) return
  clearTimeout(timer)
  asked++
  status.value = 'loading'
  items.value = []
  timer = setTimeout(() => void ask(found), props.delay)
}

function pick(item: Suggestion) {
  const at = place.value
  close()
  if (!at || !at.node.isConnected) return
  const end = at.start + 1 + at.query.length
  if (at.node.data.slice(at.start, end) !== (at.kind === 'blog' ? '@' : '#') + at.query) return
  const range = document.createRange()
  range.setStart(at.node, at.start)
  range.setEnd(at.node, end)
  range.deleteContents()
  // A no-break space after the inserted word: a plain one at the end of a line would collapse.
  const space = document.createTextNode(' ')
  if (item.kind === 'blog') {
    const mention = document.createElement('a')
    mention.setAttribute('data-mention', item.id)
    mention.textContent = item.label
    range.insertNode(space)
    range.insertNode(mention)
  } else {
    range.insertNode(space)
    range.insertNode(document.createTextNode(`#${item.name}`))
  }
  const caret = document.createRange()
  caret.setStartAfter(space)
  caret.collapse(true)
  const selection = window.getSelection()
  selection?.removeAllRanges()
  selection?.addRange(caret)
  // Editor.js hears the change of the block through its own observer; the input event tells everyone else.
  space.parentElement?.dispatchEvent(new InputEvent('input', { bubbles: true }))
}

function onKeydown(event: KeyboardEvent) {
  if (!open.value) return
  const count = status.value === 'found' ? items.value.length : 0
  if (event.key === 'Escape') {
    close()
  } else if (count > 0 && event.key === 'ArrowDown') {
    active.value = (active.value + 1) % count
  } else if (count > 0 && event.key === 'ArrowUp') {
    active.value = (active.value - 1 + count) % count
  } else if (count > 0 && (event.key === 'Enter' || event.key === 'Tab')) {
    pick(items.value[active.value]!)
  } else {
    return
  }
  // Before Editor.js: Enter does not split the block, the arrows do not move the caret.
  event.preventDefault()
  event.stopPropagation()
}

function onFocusOut(event: FocusEvent) {
  if (!props.holder?.contains(event.relatedTarget as Node | null)) close()
}

function listen(holder: HTMLElement | undefined, on: boolean) {
  if (!holder) return
  const method = on ? 'addEventListener' : 'removeEventListener'
  holder[method]('input', onInput)
  holder[method]('keydown', onKeydown as EventListener, true)
  holder[method]('focusout', onFocusOut as EventListener)
  holder[method]('click', onInput)
}

watch(
  () => props.holder,
  (holder, before) => {
    listen(before, false)
    listen(holder, true)
  },
  { immediate: true },
)

watch(active, async () => {
  await nextTick()
  document.getElementById(`${listId}-${active.value}`)?.scrollIntoView?.({ block: 'nearest' })
})

onBeforeUnmount(() => {
  listen(props.holder, false)
  clearTimeout(timer)
})

defineExpose({ close })
</script>

<template>
  <Teleport to="body">
    <div
      v-if="open"
      class="editor-suggestions"
      :style="position"
      data-testid="editor-suggestions"
      :data-state="status"
      @mousedown.prevent
    >
      <p v-if="status !== 'found'" class="editor-suggestions__status" role="status">
        {{
          status === 'loading'
            ? t('mention.loading')
            : status === 'empty'
              ? t('mention.empty')
              : t('mention.failed')
        }}
      </p>
      <ul
        v-else
        :id="listId"
        class="editor-suggestions__list"
        role="listbox"
        :aria-label="place?.kind === 'blog' ? t('mention.blogs') : t('mention.tags')"
      >
        <li
          v-for="(item, index) in items"
          :id="`${listId}-${index}`"
          :key="item.kind === 'blog' ? item.id : item.name"
          role="option"
          class="editor-suggestions__item"
          :class="{ 'editor-suggestions__item--active': index === active }"
          :aria-selected="index === active"
          data-testid="editor-suggestion"
          @click="pick(item)"
          @mouseenter="active = index"
        >
          <template v-if="item.kind === 'blog'">
            <span class="editor-suggestions__name" dir="auto">{{ item.label }}</span>
            <span v-if="item.nickname" class="editor-suggestions__hint">@{{ item.nickname }}</span>
          </template>
          <template v-else>
            <span class="editor-suggestions__name" dir="auto">#{{ item.name }}</span>
            <span class="editor-suggestions__hint">{{ item.posts }}</span>
          </template>
        </li>
      </ul>
    </div>
  </Teleport>
</template>

<style scoped>
.editor-suggestions {
  position: fixed;
  z-index: 60;
  width: var(--size-aside);
  max-height: calc(6 * var(--size-touch));
  overflow-y: auto;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  box-shadow: 0 var(--space-2) var(--space-6) var(--color-shadow);
}

/* A phone: the list takes the screen's width under the caret. */
@media (max-width: 639px) {
  .editor-suggestions {
    left: var(--space-4);
    right: var(--space-4);
    width: auto;
  }
}

.editor-suggestions__status {
  margin: 0;
  padding: var(--space-2) var(--space-3);
  color: var(--color-muted);
}

.editor-suggestions__list {
  margin: 0;
  padding: var(--space-1) 0;
  list-style: none;
}

.editor-suggestions__item {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  cursor: pointer;
}

.editor-suggestions__item--active {
  background: var(--color-surface-subtle);
}

.editor-suggestions__name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.editor-suggestions__hint {
  flex-shrink: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>

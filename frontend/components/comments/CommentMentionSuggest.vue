<script setup lang="ts">
// The suggestion of mentions under a comment's field (E09-11, ADR-0165, docs/ui/comments.md). `@` and the start of a
// name right before the caret open a list under the field once typing pauses (`delay`, 250 ms): the people of this
// discussion first (marked «в обсуждении»), then personal blogs found by name or nickname. ↑ and ↓ move through it,
// Enter or Tab picks, Esc closes the list (not the form); a tap or a click picks too, and the caret stays in the field.
// The form puts the picked name in place of what was typed (`pick`) and remembers the blog it stands for.
import { nextTick, onBeforeUnmount, ref, watch } from 'vue'
import {
  mentionSuggestions,
  type CommentMentionSource,
  type MentionSuggestion,
} from '../../api/comment-mentions'
import { triggerIn } from '../../editor/mentions'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    /** The field watched. */
    field?: HTMLTextAreaElement
    postId: string
    source: CommentMentionSource
    /** Milliseconds of quiet typing before the suggestion asks. */
    delay?: number
    /** The form is pinned to the bottom of a phone (E09-16): the list opens over the field, not under it. */
    above?: boolean
  }>(),
  { field: undefined, delay: 250, above: false },
)

const emit = defineEmits<{ pick: [item: MentionSuggestion, start: number, end: number] }>()

const listId = `comment-mentions-${Math.random().toString(36).slice(2, 10)}`

/** Where the asking text is in the field: the `@` and what follows it. */
interface Place {
  query: string
  start: number
}

const place = ref<Place | null>(null)
const status = ref<'loading' | 'found' | 'empty' | 'error'>('loading')
const items = ref<MentionSuggestion[]>([])
const active = ref(0)

let timer: ReturnType<typeof setTimeout> | undefined
let asked = 0

function close() {
  clearTimeout(timer)
  asked++
  place.value = null
  items.value = []
}

function currentPlace(): Place | null {
  const field = props.field
  if (!field || field.selectionStart !== field.selectionEnd) return null
  const trigger = triggerIn(field.value, field.selectionStart)
  return trigger?.kind === 'blog' ? { query: trigger.query, start: trigger.start } : null
}

async function ask(found: Place) {
  const id = ++asked
  status.value = 'loading'
  const result = await mentionSuggestions(props.source, props.postId, found.query)
  if (id !== asked) return
  items.value = result ?? []
  active.value = 0
  status.value = result === null ? 'error' : result.length === 0 ? 'empty' : 'found'
}

function onInput() {
  const found = currentPlace()
  if (!found) {
    if (place.value) close()
    return
  }
  const same = place.value?.query === found.query && place.value.start === found.start
  place.value = found
  if (same) return
  clearTimeout(timer)
  asked++
  status.value = 'loading'
  items.value = []
  timer = setTimeout(() => void ask(found), props.delay)
}

function pick(item: MentionSuggestion) {
  const at = place.value
  close()
  const field = props.field
  if (!at || !field) return
  const end = at.start + 1 + at.query.length
  if (field.value.slice(at.start, end) !== `@${at.query}`) return
  emit('pick', item, at.start, end)
}

function onKeydown(event: KeyboardEvent) {
  if (!place.value) return
  const count = status.value === 'found' ? items.value.length : 0
  if (event.key === 'Escape') {
    close()
  } else if (count > 0 && event.key === 'ArrowDown') {
    active.value = (active.value + 1) % count
  } else if (count > 0 && event.key === 'ArrowUp') {
    active.value = (active.value - 1 + count) % count
  } else if (
    count > 0 &&
    (event.key === 'Enter' || event.key === 'Tab') &&
    !event.ctrlKey &&
    !event.metaKey
  ) {
    pick(items.value[active.value]!)
  } else {
    return
  }
  // Before the form: Esc does not close it, Enter does not break the line.
  event.preventDefault()
  event.stopImmediatePropagation()
}

function onBlur() {
  close()
}

function listen(field: HTMLTextAreaElement | undefined, on: boolean) {
  if (!field) return
  const method = on ? 'addEventListener' : 'removeEventListener'
  field[method]('input', onInput)
  field[method]('click', onInput)
  field[method]('keydown', onKeydown as EventListener, true)
  field[method]('blur', onBlur)
}

watch(
  () => props.field,
  (field, before) => {
    listen(before, false)
    listen(field, true)
  },
  { immediate: true },
)

watch(active, async () => {
  await nextTick()
  document.getElementById(`${listId}-${active.value}`)?.scrollIntoView?.({ block: 'nearest' })
})

onBeforeUnmount(() => {
  listen(props.field, false)
  clearTimeout(timer)
})
</script>

<template>
  <div
    v-if="place"
    class="comment-mentions"
    :class="{ 'comment-mentions--above': above }"
    data-testid="comment-mentions"
    :data-state="status"
    @mousedown.prevent
  >
    <p v-if="status !== 'found'" class="comment-mentions__status" role="status">
      {{
        status === 'loading'
          ? t('mention.loading')
          : status === 'empty'
            ? t('mention.empty')
            : t('mention.failed')
      }}
    </p>
    <ul v-else :id="listId" class="comment-mentions__list" role="listbox" :aria-label="t('mention.blogs')">
      <li
        v-for="(item, index) in items"
        :id="`${listId}-${index}`"
        :key="item.id"
        role="option"
        class="comment-mentions__item"
        :class="{ 'comment-mentions__item--active': index === active }"
        :aria-selected="index === active"
        :data-participant="item.participant ? 'true' : undefined"
        data-testid="comment-mention"
        @click="pick(item)"
        @mouseenter="active = index"
      >
        <span class="comment-mentions__name" dir="auto">{{ item.label }}</span>
        <span class="comment-mentions__hint">{{
          item.participant ? t('mention.participant') : item.nickname ? `@${item.nickname}` : ''
        }}</span>
      </li>
    </ul>
  </div>
</template>

<style scoped>
.comment-mentions {
  position: absolute;
  top: 100%;
  left: 0;
  z-index: 60;
  width: min(100%, var(--size-aside));
  max-height: calc(6 * var(--size-touch));
  overflow-y: auto;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  box-shadow: 0 var(--space-2) var(--space-6) var(--color-shadow);
}

/* No taller than what the pinned form leaves of the visible part of the window (useBottomForm). */
.comment-mentions--above {
  top: auto;
  bottom: 100%;
  width: 100%;
  max-height: min(calc(6 * var(--size-touch)), var(--bottom-form-free, 100vh));
}

.comment-mentions__status {
  margin: 0;
  padding: var(--space-2) var(--space-3);
  color: var(--color-muted);
}

.comment-mentions__list {
  margin: 0;
  padding: var(--space-1) 0;
  list-style: none;
}

.comment-mentions__item {
  display: flex;
  align-items: baseline;
  justify-content: space-between;
  gap: var(--space-2);
  min-height: var(--size-touch);
  padding: var(--space-2) var(--space-3);
  cursor: pointer;
}

.comment-mentions__item--active {
  background: var(--color-surface-subtle);
}

.comment-mentions__name {
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.comment-mentions__hint {
  flex-shrink: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>

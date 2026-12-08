<script setup lang="ts">
// The list of dialogs (E13-02, FR-MSG, ADR-0202) at /messages: the latest activity first, each row with the other
// person's avatar and name, the start of the last message («Вы: » before the person's own) and its time, and the number
// of the unread messages; a row with unread ones has the subtle background. The next page comes with «Показать ещё», by
// the cursor of the page before. States: a skeleton of five rows, «Диалогов пока нет», a failure with «Повторить». The
// calls come in as `api` (api/messages.ts), so the list is tested without a server. A row opens the dialog's screen
// at /messages/{id} (E13-03). A message changed or deleted while the list is open (E13-05, ADR-0216) must not stay readable
// in a row: the list shown is read again without the skeleton, also after a break of the channel.
// The field above the list (E13-07) finds the dialogs by the other person's name or nickname after a pause in typing; the
// API looks through all of them, not only the rows shown. Clearing it brings the list back as it was, with its pages and
// its scroll, and then reads it again quietly.
import { computed, nextTick, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import {
  appendDialogs,
  dialogSearchMaxLength,
  messageDeletedType,
  messageEditedType,
  peerName,
  previewText,
  type DialogPage,
  type DialogSummary,
  type DialogsApi,
} from '../../api/messages'
import { badgeText } from '../../api/notifications'
import type { RealtimeChannel } from '../../realtime/channel'
import { locale, t } from '../../i18n'

const props = withDefaults(
  defineProps<{ api: DialogsApi; channel?: Pick<RealtimeChannel, 'on' | 'onReconnect'> | null }>(),
  { channel: null },
)

/** How long the search waits after the last key, in milliseconds. */
const searchPause = 300

const state = ref<'loading' | 'error' | 'ready'>('loading')
const items = ref<DialogSummary[]>([])
const cursor = ref<string | null>(null)
const loadingMore = ref(false)
const moreFailed = ref(false)
const search = ref('')
/** The text the shown rows are searched by; empty for the whole list. */
const searched = ref('')

const timeFormat = new Intl.DateTimeFormat(locale, {
  day: 'numeric',
  month: 'short',
  hour: '2-digit',
  minute: '2-digit',
})

function pageOf(body: unknown): DialogPage | null {
  const page = body as DialogPage | undefined
  return Array.isArray(page?.items) ? page : null
}

// Every first page and every return to the list starts a new reading: what an older one still brings is dropped.
let reading = 0
async function load() {
  const current = ++reading
  state.value = 'loading'
  loadingMore.value = false
  const result = await props.api.load(null, searched.value)
  if (current !== reading) return
  const page = result.status === 200 ? pageOf(result.body) : null
  if (!page) {
    state.value = 'error'
    return
  }
  items.value = page.items
  cursor.value = page.nextCursor ?? null
  moreFailed.value = false
  state.value = 'ready'
}

async function loadMore() {
  if (!cursor.value || loadingMore.value) return
  const current = reading
  loadingMore.value = true
  const result = await props.api.load(cursor.value, searched.value)
  if (current !== reading) return
  loadingMore.value = false
  const page = result.status === 200 ? pageOf(result.body) : null
  if (!page) {
    moreFailed.value = true
    return
  }
  moreFailed.value = false
  items.value = appendDialogs(items.value, page.items)
  cursor.value = page.nextCursor ?? null
}

// Reads again as many rows as are shown; a failed read leaves them, and of two reads at once the later one counts.
let refreshes = 0
async function refresh() {
  if (state.value !== 'ready') return
  const turn = ++refreshes
  const current = reading
  let fresh: DialogSummary[] = []
  let next: string | null = null
  do {
    const result = await props.api.load(next, searched.value)
    const page = result.status === 200 ? pageOf(result.body) : null
    if (!page || turn !== refreshes || current !== reading) return
    fresh = appendDialogs(fresh, page.items)
    next = page.nextCursor ?? null
  } while (next && fresh.length < items.value.length)
  items.value = fresh
  cursor.value = next
}

// The whole list as it was when the search began.
let whole: { items: DialogSummary[]; cursor: string | null; scroll: number } | null = null

async function showWhole(list: NonNullable<typeof whole>) {
  reading++
  whole = null
  items.value = list.items
  cursor.value = list.cursor
  loadingMore.value = false
  moreFailed.value = false
  state.value = 'ready'
  void refresh()
  await nextTick()
  if (window.scrollY !== list.scroll) window.scrollTo(0, list.scroll)
}

function applySearch() {
  const query = search.value.trim()
  if (query === searched.value) return
  if (searched.value === '' && state.value === 'ready')
    whole = { items: items.value, cursor: cursor.value, scroll: window.scrollY }
  searched.value = query
  if (query === '' && whole) void showWhole(whole)
  else void load()
}

let timer: ReturnType<typeof setTimeout> | undefined
watch(search, (value) => {
  clearTimeout(timer)
  if (value.trim()) timer = setTimeout(applySearch, searchPause)
  else applySearch()
})

// The rows kept aside may hold a text that was changed or deleted: they are not shown again but read anew.
function messagesChanged() {
  whole = null
  void refresh()
}

let stop: (() => void) | null = null
onMounted(() => {
  if (props.channel) {
    const offEvent = props.channel.on((event) => {
      if (!event.topic.startsWith('account:')) return
      if (event.type === messageEditedType || event.type === messageDeletedType) messagesChanged()
    })
    const offReconnect = props.channel.onReconnect(messagesChanged)
    stop = () => {
      offEvent()
      offReconnect()
    }
  }
  void load()
})
onBeforeUnmount(() => {
  clearTimeout(timer)
  reading++
  stop?.()
})

const hasMore = computed(() => cursor.value !== null)
const emptyText = computed(() =>
  searched.value ? t('messages.notFound', { query: searched.value }) : t('messages.empty'),
)
// What a screen reader hears after a search: the rows change away from the field.
const foundText = computed(() => {
  if (!searched.value || state.value !== 'ready') return ''
  return items.value.length === 0 ? emptyText.value : t('messages.found', { count: items.value.length })
})
</script>

<template>
  <div class="dialogs" data-testid="dialog-list" :aria-busy="state === 'loading'">
    <div class="dialogs__search">
      <input
        v-model="search"
        type="search"
        class="dialogs__search-field"
        :aria-label="t('messages.search')"
        :placeholder="t('messages.searchPlaceholder')"
        :maxlength="dialogSearchMaxLength"
        autocomplete="off"
        enterkeyhint="search"
        data-testid="dialogs-search"
      />
    </div>

    <div v-if="state === 'loading'" class="dialogs__list" data-testid="dialogs-loading">
      <span class="visually-hidden" role="status">{{ t('messages.loading') }}</span>
      <div v-for="n in 5" :key="n" class="dialogs__skeleton">
        <UiSkeleton shape="avatar" size="md" />
        <div class="dialogs__skeleton-text">
          <UiSkeleton size="sm" width="40%" />
          <UiSkeleton size="sm" width="80%" />
        </div>
      </div>
    </div>

    <UiState v-else-if="state === 'error'" tone="error" data-testid="dialogs-error">
      {{ t('messages.failed') }}
      <template #actions>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </template>
    </UiState>

    <UiState v-else-if="items.length === 0" data-testid="dialogs-empty">
      {{ emptyText }}
    </UiState>

    <template v-else>
      <ul class="dialogs__list">
        <li
          v-for="item in items"
          :key="item.id"
          :class="['dialogs__item', { 'dialogs__item--unread': item.unread > 0 }]"
          data-testid="dialog"
          :data-unread="item.unread"
        >
          <NuxtLink :to="`/messages/${item.id}`" class="dialogs__link" data-testid="dialog-link">
            <UiAvatar :name="peerName(item)" :sources="item.peer.avatarSources" decorative />
            <span class="dialogs__body">
              <span class="dialogs__head">
                <strong class="dialogs__name">{{ peerName(item) }}</strong>
                <time class="dialogs__time" :datetime="item.lastMessageAt">{{
                  timeFormat.format(new Date(item.lastMessageAt))
                }}</time>
              </span>
              <span class="dialogs__head">
                <span class="dialogs__preview" data-testid="dialog-preview">{{ previewText(item) }}</span>
                <span
                  v-if="item.unread > 0"
                  class="dialogs__badge"
                  aria-hidden="true"
                  data-testid="dialog-unread"
                  >{{ badgeText(item.unread) }}</span
                >
                <span v-if="item.unread > 0" class="visually-hidden">{{
                  t('messages.unread', { count: item.unread })
                }}</span>
              </span>
            </span>
          </NuxtLink>
        </li>
      </ul>
      <div v-if="hasMore || moreFailed" class="dialogs__more">
        <p v-if="moreFailed" class="dialogs__error" role="alert">{{ t('messages.moreFailed') }}</p>
        <UiButton variant="secondary" :loading="loadingMore" data-testid="dialogs-more" @click="loadMore()">
          {{ moreFailed ? t('common.retry') : t('messages.more') }}
        </UiButton>
      </div>
    </template>
    <p class="visually-hidden" role="status" data-testid="dialogs-found">{{ foundText }}</p>
  </div>
</template>

<style scoped>
.dialogs {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

.dialogs__search {
  padding: 0 var(--space-5) var(--space-3);
}

.dialogs__search-field {
  box-sizing: border-box;
  width: 100%;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.dialogs__list {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.dialogs__item {
  border-bottom: var(--size-border) solid var(--color-border);
}

.dialogs__link {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  box-sizing: border-box;
  min-height: var(--size-touch);
  padding: var(--space-3) var(--space-5);
  color: inherit;
  text-decoration: none;
}

.dialogs__link:hover {
  background: var(--color-surface-subtle);
}

.dialogs__link:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: calc(-1 * var(--size-focus-ring));
}

.dialogs__item--unread {
  background: var(--color-surface-subtle);
}

.dialogs__body {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
}

.dialogs__head {
  display: flex;
  align-items: center;
  gap: var(--space-2);
  min-width: 0;
}

.dialogs__name {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.dialogs__time {
  flex: none;
  color: var(--color-muted);
  font-size: var(--font-size-xs);
}

.dialogs__preview {
  flex: 1;
  min-width: 0;
  overflow: hidden;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.dialogs__badge {
  flex: none;
  min-width: var(--space-5);
  box-sizing: border-box;
  padding: 0 var(--space-1);
  border-radius: var(--radius-full);
  background: var(--color-accent);
  color: var(--color-on-accent);
  font-size: var(--font-size-xs);
  line-height: var(--line-height-normal);
  text-align: center;
}

.dialogs__skeleton {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  padding: var(--space-3) var(--space-5);
}

.dialogs__skeleton-text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-1);
}

.dialogs__more {
  display: flex;
  flex-direction: column;
  align-items: flex-start;
  gap: var(--space-2);
  padding: var(--space-4) var(--space-5);
}

.dialogs__error {
  margin: 0;
  color: var(--color-danger);
}
</style>

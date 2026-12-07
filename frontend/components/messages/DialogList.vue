<script setup lang="ts">
// The list of dialogs (E13-02, FR-MSG, ADR-0202) at /messages: the latest activity first, each row with the other
// person's avatar and name, the start of the last message («Вы: » before the person's own) and its time, and the number
// of the unread messages; a row with unread ones has the subtle background. The next page comes with «Показать ещё», by
// the cursor of the page before. States: a skeleton of five rows, «Диалогов пока нет», a failure with «Повторить». The
// calls come in as `api` (api/messages.ts), so the list is tested without a server. A row opens the dialog's screen
// at /messages/{id} (E13-03). A message changed or deleted while the list is open (E13-05, ADR-0216) must not stay readable
// in a row: the list shown is read again without the skeleton, also after a break of the channel.
import { computed, onBeforeUnmount, onMounted, ref } from 'vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import {
  appendDialogs,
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

const state = ref<'loading' | 'error' | 'ready'>('loading')
const items = ref<DialogSummary[]>([])
const cursor = ref<string | null>(null)
const loadingMore = ref(false)
const moreFailed = ref(false)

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

async function load() {
  state.value = 'loading'
  const result = await props.api.load()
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
  loadingMore.value = true
  const result = await props.api.load(cursor.value)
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
  let fresh: DialogSummary[] = []
  let next: string | null = null
  do {
    const result = await props.api.load(next)
    const page = result.status === 200 ? pageOf(result.body) : null
    if (!page || turn !== refreshes) return
    fresh = appendDialogs(fresh, page.items)
    next = page.nextCursor ?? null
  } while (next && fresh.length < items.value.length)
  items.value = fresh
  cursor.value = next
}

let stop: (() => void) | null = null
onMounted(() => {
  if (props.channel) {
    const offEvent = props.channel.on((event) => {
      if (!event.topic.startsWith('account:')) return
      if (event.type === messageEditedType || event.type === messageDeletedType) void refresh()
    })
    const offReconnect = props.channel.onReconnect(() => void refresh())
    stop = () => {
      offEvent()
      offReconnect()
    }
  }
  void load()
})
onBeforeUnmount(() => stop?.())

const hasMore = computed(() => cursor.value !== null)
</script>

<template>
  <div class="dialogs" data-testid="dialog-list" :aria-busy="state === 'loading'">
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
      {{ t('messages.empty') }}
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
  </div>
</template>

<style scoped>
.dialogs {
  display: flex;
  flex-direction: column;
  min-width: 0;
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

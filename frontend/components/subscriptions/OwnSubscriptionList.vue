<script setup lang="ts">
// The section «Подписки» (E11-05, FR-SUB, ADR-0130): the person's own blogs and topics, the newest subscriptions
// first, with a search by name or address, the kinds «Все» / «Блоги» / «Темы», a box on every row, «Выбрать все» and
// «Отписаться (N)», which drops every chosen subscription in one action. «Показать ещё» reads the next page. The states
// of docs/ui/README.md: skeletons while loading, a quiet text when there is nothing (no subscriptions of the kind, or
// none for the search), an error with «Повторить». The page (pages/subscriptions.vue) holds the state.
import { computed } from 'vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import { blogTitle } from '../../api/profiles'
import { subsitePath } from '../../api/posts'
import type { SubscriptionCard } from '../../api/subscriptions'
import {
  ownSubscriptionKinds,
  ownSubscriptionQueryMaxLength,
  type OwnSubscriptionKind,
} from '../../api/own-subscriptions'
import { t } from '../../i18n'

export type OwnSubscriptionListState =
  | { status: 'loading' }
  | { status: 'error' }
  | { status: 'found'; cards: SubscriptionCard[]; hasMore: boolean }

const props = withDefaults(
  defineProps<{
    state: OwnSubscriptionListState
    /** The text the shown rows were searched by; empty for every subscription. */
    searched?: string
    loadingMore?: boolean
    moreFailed?: boolean
    /** The unsubscribe is under way: the boxes and the button wait. */
    unsubscribing?: boolean
  }>(),
  { searched: '', loadingMore: false, moreFailed: false, unsubscribing: false },
)
const search = defineModel<string>('search', { default: '' })
const kind = defineModel<OwnSubscriptionKind>('kind', { default: 'all' })
/** The ids of the chosen rows. */
const selected = defineModel<string[]>('selected', { default: () => [] })
const emit = defineEmits<{ retry: []; more: []; unsubscribe: [] }>()

const kindLabels: Record<OwnSubscriptionKind, string> = {
  all: t('ownSubscriptions.all'),
  personal: t('ownSubscriptions.personal'),
  topic: t('ownSubscriptions.topic'),
}

const cards = computed(() => (props.state.status === 'found' ? props.state.cards : []))
const allChosen = computed(
  () => cards.value.length > 0 && cards.value.every((card) => selected.value.includes(card.id)),
)

const emptyText = computed(() => {
  const query = props.searched.trim()
  if (query) return t('ownSubscriptions.notFound', { query })
  if (kind.value === 'personal') return t('ownSubscriptions.emptyPersonal')
  if (kind.value === 'topic') return t('ownSubscriptions.emptyTopic')
  return t('ownSubscriptions.empty')
})

function choose(id: string, on: boolean) {
  selected.value = on ? [...new Set([...selected.value, id])] : selected.value.filter((item) => item !== id)
}

function chooseAll(on: boolean) {
  selected.value = on ? cards.value.map((card) => card.id) : []
}

const checked = (event: Event) => (event.target as HTMLInputElement).checked
</script>

<template>
  <div class="own-subscriptions" data-testid="own-subscriptions">
    <input
      v-model="search"
      type="search"
      class="own-subscriptions__search"
      :aria-label="t('ownSubscriptions.search')"
      :placeholder="t('ownSubscriptions.searchPlaceholder')"
      :maxlength="ownSubscriptionQueryMaxLength"
      enterkeyhint="search"
      data-testid="own-subscriptions-search"
    />
    <div class="own-subscriptions__kinds" role="group" :aria-label="t('ownSubscriptions.kinds')">
      <button
        v-for="item in ownSubscriptionKinds"
        :key="item"
        type="button"
        class="own-subscriptions__kind"
        :aria-pressed="kind === item ? 'true' : 'false'"
        :data-testid="`own-subscriptions-kind-${item}`"
        @click="kind = item"
      >
        {{ kindLabels[item] }}
      </button>
    </div>

    <div
      v-if="state.status === 'loading'"
      class="own-subscriptions__card"
      aria-busy="true"
      data-testid="own-subscriptions-loading"
    >
      <span class="visually-hidden" role="status">{{ t('ownSubscriptions.loading') }}</span>
      <div v-for="row in 4" :key="row" class="own-subscriptions__row">
        <UiSkeleton shape="avatar" size="md" />
        <span class="own-subscriptions__text"><UiSkeleton width="50%" /></span>
      </div>
    </div>

    <UiState v-else-if="state.status === 'error'" tone="error">
      {{ t('ownSubscriptions.failed') }}
      <template #actions>
        <UiButton
          variant="secondary"
          size="sm"
          data-testid="own-subscriptions-retry"
          @click="emit('retry')"
          >{{ t('common.retry') }}</UiButton
        >
      </template>
    </UiState>

    <UiState v-else-if="state.cards.length === 0" data-testid="own-subscriptions-empty">{{
      emptyText
    }}</UiState>

    <template v-else>
      <div class="own-subscriptions__toolbar">
        <label class="own-subscriptions__all">
          <input
            type="checkbox"
            :checked="allChosen"
            :disabled="unsubscribing"
            data-testid="own-subscriptions-select-all"
            @change="chooseAll(checked($event))"
          />
          {{ t('ownSubscriptions.selectAll') }}
        </label>
        <UiButton
          variant="secondary"
          size="sm"
          :disabled="selected.length === 0"
          :loading="unsubscribing"
          data-testid="own-subscriptions-unsubscribe"
          @click="emit('unsubscribe')"
          >{{
            selected.length > 0
              ? t('ownSubscriptions.unsubscribeCount', { count: selected.length })
              : t('ownSubscriptions.unsubscribe')
          }}</UiButton
        >
      </div>
      <ul class="own-subscriptions__card own-subscriptions__items" :aria-label="t('ownSubscriptions.list')">
        <li
          v-for="card in state.cards"
          :key="card.id"
          class="own-subscriptions__row"
          data-testid="own-subscription"
        >
          <input
            type="checkbox"
            class="own-subscriptions__box"
            :checked="selected.includes(card.id)"
            :disabled="unsubscribing"
            :aria-label="t('ownSubscriptions.select', { name: blogTitle(card) })"
            data-testid="own-subscription-select"
            @change="choose(card.id, checked($event))"
          />
          <NuxtLink :to="subsitePath(card)" class="own-subscriptions__link">
            <UiAvatar :name="blogTitle(card)" :sources="card.avatarSources" size="md" decorative />
            <span class="own-subscriptions__text">
              <span class="own-subscriptions__name" data-testid="own-subscription-name">{{
                blogTitle(card)
              }}</span>
              <span v-if="card.type === 'topic'" class="own-subscriptions__muted">{{
                t('subscriptionList.topic')
              }}</span>
            </span>
          </NuxtLink>
        </li>
      </ul>
      <p v-if="moreFailed" class="own-subscriptions__muted" role="alert">
        {{ t('ownSubscriptions.moreFailed') }}
      </p>
      <UiButton
        v-if="state.hasMore"
        variant="secondary"
        :loading="loadingMore"
        data-testid="own-subscriptions-more"
        @click="emit('more')"
        >{{ moreFailed ? t('common.retry') : t('subscriptionList.more') }}</UiButton
      >
    </template>
  </div>
</template>

<style scoped>
.own-subscriptions {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
}

.own-subscriptions__search {
  width: 100%;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.own-subscriptions__kinds {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.own-subscriptions__kind {
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-full);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
  cursor: pointer;
}

.own-subscriptions__kind[aria-pressed='true'] {
  border-color: var(--color-accent);
  background: var(--color-accent);
  color: var(--color-on-accent);
}

.own-subscriptions__toolbar {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-2);
}

.own-subscriptions__all {
  display: inline-flex;
  align-items: center;
  gap: var(--space-2);
  min-height: var(--size-touch);
}

.own-subscriptions__card {
  padding: var(--space-2) var(--space-4);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}

.own-subscriptions__items {
  display: flex;
  flex-direction: column;
  margin: 0;
  list-style: none;
}

.own-subscriptions__row {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-width: 0;
  min-height: var(--size-touch);
  padding: var(--space-2) 0;
}

.own-subscriptions__box {
  flex: none;
  width: var(--space-5);
  height: var(--space-5);
}

.own-subscriptions__link {
  display: flex;
  flex: 1;
  align-items: center;
  gap: var(--space-3);
  min-width: 0;
  color: inherit;
  text-decoration: none;
}

.own-subscriptions__text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-width: 0;
}

.own-subscriptions__name {
  overflow: hidden;
  font-weight: var(--font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.own-subscriptions__muted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

/* The page has no side margins on a phone: what stands outside the cards keeps its own. */
@media (max-width: 639px) {
  .own-subscriptions__search {
    width: calc(100% - 2 * var(--space-4));
    margin: 0 var(--space-4);
  }

  .own-subscriptions__kinds,
  .own-subscriptions__toolbar {
    padding: 0 var(--space-4);
  }
}
</style>

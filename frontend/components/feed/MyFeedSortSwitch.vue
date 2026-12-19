<script setup lang="ts">
// The order of «Моя лента» (E08-04a, FR-FEED, ADR-0089): «По дате» and «По популярности». The order in use is pressed;
// choosing the other asks the page to read the feed again in it. The page remembers the choice in the account.
import { myFeedSorts, type MyFeedSort } from '../../api/feeds'
import { t } from '../../i18n'

defineProps<{ current: MyFeedSort }>()
const emit = defineEmits<{ choose: [sort: MyFeedSort] }>()

const labels = {
  date: t('feed.mySortDate'),
  popular: t('feed.mySortPopular'),
} satisfies Record<MyFeedSort, string>
</script>

<template>
  <div class="my-feed-sort" role="group" :aria-label="t('feed.mySort')" data-testid="my-feed-sort">
    <button
      v-for="sort in myFeedSorts"
      :key="sort"
      type="button"
      class="my-feed-sort__option"
      :aria-pressed="sort === current"
      :data-sort="sort"
      @click="sort === current || emit('choose', sort)"
    >
      {{ labels[sort] }}
    </button>
  </div>
</template>

<style scoped>
.my-feed-sort {
  display: flex;
  gap: var(--space-1);
  padding: 0 var(--space-3);
  overflow-x: auto;
  border-radius: var(--radius-lg);
  background: var(--color-surface);
  scrollbar-width: none;
}

.my-feed-sort__option {
  display: inline-flex;
  flex: none;
  align-items: center;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: 0;
  border-bottom: var(--size-focus-ring) solid transparent;
  background: none;
  color: var(--color-muted);
  font: inherit;
  font-weight: var(--font-weight-medium);
  white-space: nowrap;
  cursor: pointer;
}

.my-feed-sort__option:hover {
  color: var(--color-text);
}

.my-feed-sort__option[aria-pressed='true'] {
  border-bottom-color: var(--color-accent);
  color: var(--color-text);
}

.my-feed-sort__option:focus-visible {
  outline-offset: calc(-1 * var(--size-focus-ring));
}
</style>

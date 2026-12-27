<script setup lang="ts">
// The frame of the section «Рейтинг» (FR-SEARCH, docs/ui/README.md): the search field with «Отмена» (E14-03, ADR-0124)
// and, when nothing is searched, the links between the lists of the section: the top of blogs at /rating (E14-04,
// ADR-0206), the topics at /rating/topics (E14-05, ADR-0220) and the recommended posts at /rating/posts (E14-06, ADR-0221).
import { ref, watch } from 'vue'
import { maxQueryLength, normalizeQuery } from '../../api/search'
import { t } from '../../i18n'

export type RatingSection = 'blogs' | 'topics' | 'posts'

const props = withDefaults(defineProps<{ heading: string; section: RatingSection; query?: string }>(), {
  query: '',
})
const emit = defineEmits<{ search: [query: string]; cancel: [] }>()

const sections: readonly { id: RatingSection; to: string }[] = [
  { id: 'blogs', to: '/rating' },
  { id: 'topics', to: '/rating/topics' },
  { id: 'posts', to: '/rating/posts' },
]

const field = ref(props.query)
watch(
  () => props.query,
  (value) => {
    field.value = value
  },
)

function search() {
  const value = normalizeQuery(field.value)
  if (value && value.length <= maxQueryLength) emit('search', value)
}

function cancel() {
  field.value = ''
  emit('cancel')
}
</script>

<template>
  <section class="rating-search" aria-labelledby="rating-search-title" data-testid="rating-search">
    <h1 id="rating-search-title" class="visually-hidden">{{ heading }}</h1>
    <form class="rating-search__form" role="search" @submit.prevent="search()">
      <input
        v-model="field"
        type="search"
        class="rating-search__field"
        :aria-label="t('searchResults.field')"
        :placeholder="t('searchResults.placeholder')"
        :maxlength="maxQueryLength"
        enterkeyhint="search"
        data-testid="rating-search-field"
      />
      <button
        v-if="query || field"
        type="button"
        class="rating-search__cancel"
        data-testid="rating-search-cancel"
        @click="cancel()"
      >
        {{ t('searchResults.cancel') }}
      </button>
    </form>
    <nav
      v-if="!query"
      class="rating-search__sections"
      :aria-label="t('ratingSections.label')"
      data-testid="rating-sections"
    >
      <NuxtLink
        v-for="item in sections"
        :key="item.id"
        :to="item.to"
        class="rating-search__section"
        :aria-current="item.id === section ? 'page' : undefined"
        >{{ t(`ratingSections.${item.id}`) }}</NuxtLink
      >
    </nav>
    <slot />
  </section>
</template>

<style scoped>
.rating-search {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  min-width: 0;
}

.rating-search__form {
  display: flex;
  align-items: center;
  gap: var(--space-2);
}

.rating-search__field {
  flex: 1;
  min-width: 0;
  min-height: var(--size-touch);
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.rating-search__cancel {
  flex: none;
  min-height: var(--size-touch);
  padding: 0 var(--space-2);
  border: 0;
  background: none;
  color: var(--color-accent);
  font: inherit;
  cursor: pointer;
}

.rating-search__sections {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
}

.rating-search__section {
  display: inline-flex;
  align-items: center;
  min-height: var(--size-touch);
  padding: 0 var(--space-4);
  border-radius: var(--radius-md);
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
  text-decoration: none;
}

.rating-search__section:hover,
.rating-search__section[aria-current='page'] {
  background: var(--color-surface);
}

.rating-search__section[aria-current='page'] {
  font-weight: var(--font-weight-bold);
}

/* The page has no side margins on a phone: what stands outside the cards keeps its own. */
@media (max-width: 639px) {
  .rating-search__form,
  .rating-search__sections {
    padding: 0 var(--space-4);
  }
}
</style>

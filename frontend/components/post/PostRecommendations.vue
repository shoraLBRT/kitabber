<script setup lang="ts">
// «Читайте также» at the end of a published post's page (E07-12, FR-POST, docs/ui/post.md, ADR-0211): 3 to 6 cards of
// embedded posts (EmbeddedPostCard, ADR-0160), in two columns where there is room. The list is the reader's own, so it is
// read in the browser (/bff/recommendations) once the block comes within a screen of the view: it delays neither the
// post nor its comments, and its failure is its own. States: loading (a skeleton), a failure with «Повторить», the
// cards; with nothing to recommend the block is not drawn.
import { onBeforeUnmount, onMounted, ref } from 'vue'
import EmbeddedPostCard from './EmbeddedPostCard.vue'
import UiButton from '../ui/UiButton.vue'
import UiState from '../ui/UiState.vue'
import type { RecommendationCard, Recommendations } from '../../api/recommendations'
import { t } from '../../i18n'
import { keepFocus } from '../../utils/focus'

const props = defineProps<{ postId: string }>()

const cards = ref<RecommendationCard[]>([])
const status = ref<'loading' | 'error' | 'found'>('loading')
const retrying = ref(false)

const root = ref<HTMLElement | null>(null)
let observer: IntersectionObserver | null = null

async function read() {
  try {
    const found = await $fetch<Recommendations>('/bff/recommendations', { query: { postId: props.postId } })
    cards.value = found.items
    status.value = 'found'
  } catch {
    status.value = 'error'
  }
}

// The button stays until the answer comes, then the first card takes its focus.
async function retry() {
  retrying.value = true
  await read()
  retrying.value = false
  await keepFocus(root.value, 'a')
}

onMounted(() => {
  if (typeof IntersectionObserver === 'undefined' || !root.value) {
    void read()
    return
  }
  observer = new IntersectionObserver(
    (entries) => {
      if (!entries.some((entry) => entry.isIntersecting)) return
      observer?.disconnect()
      void read()
    },
    { rootMargin: '100% 0px' },
  )
  observer.observe(root.value)
})

onBeforeUnmount(() => observer?.disconnect())
</script>

<template>
  <section
    v-if="status !== 'found' || cards.length > 0"
    ref="root"
    class="recommendations"
    aria-labelledby="recommendations-title"
    data-testid="recommendations"
  >
    <h2 id="recommendations-title" class="recommendations__title">{{ t('recommendations.title') }}</h2>

    <div
      v-if="status === 'loading'"
      class="recommendations__list"
      aria-busy="true"
      data-testid="recommendations-loading"
    >
      <span class="visually-hidden" role="status">{{ t('recommendations.loading') }}</span>
      <div v-for="n in 4" :key="n" class="recommendations__skeleton" />
    </div>

    <UiState v-else-if="status === 'error'" tone="error" data-testid="recommendations-error">
      {{ t('recommendations.loadFailed') }}
      <template #actions>
        <UiButton variant="secondary" size="sm" :loading="retrying" @click="retry">
          {{ t('common.retry') }}
        </UiButton>
      </template>
    </UiState>

    <ul v-else class="recommendations__list">
      <li v-for="card in cards" :key="card.id" class="recommendations__item" data-testid="recommendation">
        <EmbeddedPostCard :card="card" image-sizes="(min-width: 720px) 340px, 100vw" />
      </li>
    </ul>
  </section>
</template>

<style scoped>
.recommendations {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
}

.recommendations__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.recommendations__list {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, calc(var(--space-16) * 4)), 1fr));
  gap: var(--space-3);
  margin: 0;
  padding: 0;
  list-style: none;
}

/* The cards of one row are of one height. */
.recommendations__item {
  display: grid;
  min-width: 0;
}

.recommendations__skeleton {
  height: calc(var(--space-16) * 2);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>

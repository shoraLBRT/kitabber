<script setup lang="ts">
// A static page (E15-15, FR-MOD, ADR-0178): the title `h1`, the date of the last edit and the text in pieces — headings,
// paragraphs and lists. The text is plain and drawn as text, never as HTML. While no text is saved the page shows the
// placeholder of the API as the quiet «пусто» state; a failed load shows «Повторить» in place of the text.
import { computed } from 'vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import { staticPageBlocks, type StaticPage } from '../../api/static-pages'
import { formatDate, t } from '../../i18n'

const props = defineProps<{
  state: 'loading' | 'found' | 'error'
  page?: StaticPage | null
  /** The title while the page loads or failed: the name of the page in the menu. */
  fallbackTitle: string
}>()
defineEmits<{ retry: [] }>()

const blocks = computed(() =>
  props.page && !props.page.placeholder ? staticPageBlocks(props.page.body) : [],
)
const updated = computed(() =>
  props.page?.updatedAt
    ? formatDate(props.page.updatedAt, { day: 'numeric', month: 'long', year: 'numeric' })
    : null,
)
</script>

<template>
  <article class="static-page" :aria-busy="state === 'loading'" data-testid="static-page">
    <h1 class="static-page__title">{{ state === 'found' && page ? page.title : fallbackTitle }}</h1>
    <div v-if="state === 'loading'" class="static-page__body" data-testid="static-page-loading">
      <span class="visually-hidden" role="status">{{ t('staticPages.loading') }}</span>
      <UiSkeleton v-for="n in 4" :key="n" shape="text" size="reading" />
    </div>
    <UiState v-else-if="state === 'error'" tone="error">
      {{ t('staticPages.failed') }}
      <template #actions>
        <UiButton variant="secondary" @click="$emit('retry')">{{ t('common.retry') }}</UiButton>
      </template>
    </UiState>
    <UiState v-else-if="page?.placeholder" data-testid="static-page-placeholder">{{ page.body }}</UiState>
    <template v-else-if="page">
      <p v-if="updated" class="static-page__updated" data-testid="static-page-updated">
        {{ t('staticPages.updated', { date: updated }) }}
      </p>
      <div class="static-page__body" data-testid="static-page-body">
        <template v-for="(block, index) in blocks" :key="index">
          <h2 v-if="block.kind === 'heading'" class="static-page__heading">{{ block.text }}</h2>
          <ul v-else-if="block.kind === 'list'" class="static-page__list">
            <li v-for="(item, i) in block.items" :key="i">{{ item }}</li>
          </ul>
          <p v-else class="static-page__paragraph">
            <template v-for="(line, i) in block.lines" :key="i"><br v-if="i > 0" />{{ line }}</template>
          </p>
        </template>
      </div>
    </template>
  </article>
</template>

<style scoped>
.static-page {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
  padding: var(--space-6);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
  overflow-wrap: anywhere;
}

.static-page__title {
  margin: 0;
  font-size: var(--font-size-2xl);
  line-height: var(--line-height-tight);
}

.static-page__updated {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.static-page__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  font-family: var(--font-family-reading);
  font-size: var(--font-size-reading);
  line-height: var(--line-height-reading);
}

.static-page__heading {
  margin: var(--space-3) 0 0;
  font-size: var(--font-size-xl);
}

.static-page__paragraph,
.static-page__list {
  margin: 0;
}

.static-page__list {
  padding-left: var(--space-6);
}

@media (max-width: 639px) {
  /* The longest word of a title fits the line of the narrowest phone. */
  .static-page__title {
    font-size: min(var(--font-size-2xl), 7.2vw);
  }

  .static-page {
    padding: var(--space-4);
    border-radius: 0;
  }
}
</style>

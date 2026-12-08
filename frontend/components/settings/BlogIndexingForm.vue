<script setup lang="ts">
// «Скрыть блог от поисковиков» of the blog settings (spec.md §6, docs/ui/settings.md, ADR-0228): the blog's page and the
// posts in it ask search engines not to index them and leave the sitemap; readers see them as before. The choice is saved
// at once; «Изменения сохранены» confirms it, a failure puts the previous choice back with a toast. A skeleton until it is
// read, «Повторить» when it could not be.
import { onMounted, ref, useId } from 'vue'
import type { BlogIndexingApi } from '../../api/blog-indexing'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import { t } from '../../i18n'

const props = defineProps<{ api: BlogIndexingApi }>()

const state = ref<'loading' | 'loaded' | 'error'>('loading')
const noIndex = ref(false)
const toast = useToast()
const id = useId()

async function load(): Promise<void> {
  state.value = 'loading'
  const saved = await props.api.load()
  if (saved !== null) noIndex.value = saved
  state.value = saved !== null ? 'loaded' : 'error'
}
onMounted(load)

async function save(chosen: boolean): Promise<void> {
  const previous = noIndex.value
  noIndex.value = chosen
  const saved = await props.api.save(chosen)
  noIndex.value = saved ?? previous
  if (saved !== null) toast.show(t('settings.saved'), { tone: 'success' })
  else toast.show(t('settings.saveFailed'), { tone: 'error' })
}
</script>

<template>
  <section class="indexing" :aria-labelledby="`${id}-title`" data-testid="blog-indexing">
    <h2 :id="`${id}-title`" class="indexing__title">{{ t('settings.blogIndexing') }}</h2>

    <div
      v-if="state === 'loading'"
      class="indexing__body"
      aria-busy="true"
      data-testid="blog-indexing-loading"
    >
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <div class="indexing__skeleton" />
    </div>

    <div v-else-if="state === 'error'" class="indexing__body" data-testid="blog-indexing-error">
      <p class="indexing__hint" role="alert">{{ t('settings.loadFailedText') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </div>

    <div v-else class="indexing__body">
      <label class="indexing__option">
        <input
          type="checkbox"
          class="indexing__control"
          :checked="noIndex"
          :aria-describedby="`${id}-hint`"
          data-testid="blog-no-index"
          @change="save(($event.target as HTMLInputElement).checked)"
        />
        <span>{{ t('settings.blogNoIndex') }}</span>
      </label>
      <p :id="`${id}-hint`" class="indexing__hint">{{ t('settings.blogNoIndexHint') }}</p>
    </div>
  </section>
</template>

<style scoped>
.indexing,
.indexing__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.indexing__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.indexing__option {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-height: var(--size-touch);
  cursor: pointer;
}

.indexing__control {
  flex: none;
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  margin: 0;
  accent-color: var(--color-accent);
}

.indexing__hint {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.indexing__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>

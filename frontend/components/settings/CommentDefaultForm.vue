<script setup lang="ts">
// «Кто может комментировать по умолчанию» of the blog settings (E09-14, FR-PROFILE, docs/ui/settings.md, ADR-0166):
// everyone, the subscribers only or no one. It is what a new post starts with in the editor; each post may still
// choose its own, and the posts already written keep theirs. A choice is saved at once; «Изменения сохранены» confirms
// it, a failure puts the previous choice back with a toast. A skeleton until it is read, «Повторить» when it could not be.
import { onMounted, ref, useId } from 'vue'
import type { CommentDefaultApi } from '../../api/comment-default'
import { commentPolicies, type CommentPolicy } from '../../api/posts'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import { t } from '../../i18n'

const props = defineProps<{ api: CommentDefaultApi }>()

const state = ref<'loading' | 'loaded' | 'error'>('loading')
const chosen = ref<CommentPolicy>('everyone')
const toast = useToast()
const id = useId()

async function load(): Promise<void> {
  state.value = 'loading'
  const saved = await props.api.load()
  if (saved) chosen.value = saved
  state.value = saved ? 'loaded' : 'error'
}
onMounted(load)

async function save(policy: CommentPolicy): Promise<void> {
  const previous = chosen.value
  chosen.value = policy
  const saved = await props.api.save(policy)
  if (saved) {
    chosen.value = saved
    toast.show(t('settings.saved'), { tone: 'success' })
  } else {
    chosen.value = previous
    toast.show(t('settings.saveFailed'), { tone: 'error' })
  }
}

function onChange(event: Event): void {
  const value = (event.target as HTMLSelectElement).value
  const policy = commentPolicies.find((known) => known === value)
  if (policy && policy !== chosen.value) void save(policy)
}
</script>

<template>
  <section class="comment-default" :aria-labelledby="`${id}-title`" data-testid="comment-default">
    <h2 :id="`${id}-title`" class="comment-default__title">{{ t('settings.commentDefault') }}</h2>

    <div
      v-if="state === 'loading'"
      class="comment-default__body"
      aria-busy="true"
      data-testid="comment-default-loading"
    >
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <div class="comment-default__skeleton" />
    </div>

    <div v-else-if="state === 'error'" class="comment-default__body" data-testid="comment-default-error">
      <p class="comment-default__hint" role="alert">{{ t('settings.loadFailedText') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </div>

    <div v-else class="comment-default__body">
      <label :for="`${id}-select`" class="comment-default__label">
        {{ t('settings.commentDefaultLabel') }}
      </label>
      <select
        :id="`${id}-select`"
        class="comment-default__select"
        :value="chosen"
        :aria-describedby="`${id}-hint`"
        data-testid="comment-default-select"
        @change="onChange"
      >
        <option v-for="policy in commentPolicies" :key="policy" :value="policy">
          {{ t(`settings.commentDefaultOption.${policy}`) }}
        </option>
      </select>
      <p :id="`${id}-hint`" class="comment-default__hint">{{ t('settings.commentDefaultHint') }}</p>
    </div>
  </section>
</template>

<style scoped>
.comment-default,
.comment-default__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.comment-default__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.comment-default__label {
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
}

.comment-default__select {
  min-height: var(--size-touch);
  max-width: 100%;
  padding: 0 var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
  background: var(--color-surface);
  color: var(--color-text);
  font: inherit;
}

.comment-default__hint {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.comment-default__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>

<script setup lang="ts">
// «Показывать, когда я онлайн» of the blog settings (E04-09, docs/ui/settings.md, ADR-0231): off, nobody sees the person
// online and the person sees nobody, as the hint says before they choose. The choice is saved at once; «Изменения сохранены» confirms it, a failure puts the previous choice back with a toast. A skeleton until it is
// read, «Повторить» when it could not be.
import { onMounted, ref, useId } from 'vue'
import type { BlogPresenceApi } from '../../api/blog-presence'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import { t } from '../../i18n'

const props = defineProps<{ api: BlogPresenceApi }>()

const state = ref<'loading' | 'loaded' | 'error'>('loading')
const showOnline = ref(true)
const toast = useToast()
const id = useId()

async function load(): Promise<void> {
  state.value = 'loading'
  const saved = await props.api.load()
  if (saved !== null) showOnline.value = saved
  state.value = saved !== null ? 'loaded' : 'error'
}
onMounted(load)

async function save(chosen: boolean): Promise<void> {
  const previous = showOnline.value
  showOnline.value = chosen
  const saved = await props.api.save(chosen)
  showOnline.value = saved ?? previous
  if (saved !== null) toast.show(t('settings.saved'), { tone: 'success' })
  else toast.show(t('settings.saveFailed'), { tone: 'error' })
}
</script>

<template>
  <section class="presence" :aria-labelledby="`${id}-title`" data-testid="blog-presence">
    <h2 :id="`${id}-title`" class="presence__title">{{ t('settings.blogPresence') }}</h2>

    <div
      v-if="state === 'loading'"
      class="presence__body"
      aria-busy="true"
      data-testid="blog-presence-loading"
    >
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <div class="presence__skeleton" />
    </div>

    <div v-else-if="state === 'error'" class="presence__body" data-testid="blog-presence-error">
      <p class="presence__hint" role="alert">{{ t('settings.loadFailedText') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </div>

    <div v-else class="presence__body">
      <label class="presence__option">
        <input
          type="checkbox"
          class="presence__control"
          :checked="showOnline"
          :aria-describedby="`${id}-hint`"
          data-testid="blog-show-online"
          @change="save(($event.target as HTMLInputElement).checked)"
        />
        <span>{{ t('settings.blogShowOnline') }}</span>
      </label>
      <p :id="`${id}-hint`" class="presence__hint">{{ t('settings.blogShowOnlineHint') }}</p>
    </div>
  </section>
</template>

<style scoped>
.presence,
.presence__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.presence__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.presence__option {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-height: var(--size-touch);
  cursor: pointer;
}

.presence__control {
  flex: none;
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  margin: 0;
  accent-color: var(--color-accent);
}

.presence__hint {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.presence__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>

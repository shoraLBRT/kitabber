<script setup lang="ts">
// «Скрытый профиль» and «Показывать посты всем» of the privacy settings (E04-10, FR-PROFILE, docs/ui/settings.md,
// ADR-0128). A hidden profile shows guests only the blog's name, nickname and avatar and asks search engines not to
// index it; «Показывать посты всем» keeps its posts in the feeds for guests too, and means something only while the
// profile is hidden, so it is disabled otherwise. A choice is saved at once; «Изменения сохранены» confirms it, a failure
// puts the previous choice back with a toast. A skeleton until the privacy is read, «Повторить» when it could not be.
import { onMounted, ref, useId } from 'vue'
import type { PrivacyApi, ProfilePrivacy } from '../../api/privacy'
import { useToast } from '../../composables/useToast'
import UiButton from '../ui/UiButton.vue'
import { t } from '../../i18n'

const props = defineProps<{ api: PrivacyApi }>()

const state = ref<'loading' | 'loaded' | 'error'>('loading')
const privacy = ref<ProfilePrivacy>({ hiddenProfile: false, showPostsToEveryone: true })
const toast = useToast()
const id = useId()

async function load(): Promise<void> {
  state.value = 'loading'
  const saved = await props.api.load()
  if (saved) privacy.value = { ...saved }
  state.value = saved ? 'loaded' : 'error'
}
onMounted(load)

async function save(change: Partial<ProfilePrivacy>): Promise<void> {
  const previous = privacy.value
  privacy.value = { ...previous, ...change }
  const saved = await props.api.save(privacy.value)
  if (saved) {
    privacy.value = { ...saved }
    toast.show(t('settings.saved'), { tone: 'success' })
  } else {
    privacy.value = previous
    toast.show(t('settings.saveFailed'), { tone: 'error' })
  }
}

const checked = (event: Event) => (event.target as HTMLInputElement).checked
</script>

<template>
  <section class="privacy" :aria-labelledby="`${id}-title`" data-testid="profile-privacy">
    <h2 :id="`${id}-title`" class="privacy__title">{{ t('settings.profilePrivacy') }}</h2>

    <div
      v-if="state === 'loading'"
      class="privacy__body"
      aria-busy="true"
      data-testid="profile-privacy-loading"
    >
      <span class="visually-hidden" role="status">{{ t('settings.loading') }}</span>
      <div v-for="n in 2" :key="n" class="privacy__skeleton" />
    </div>

    <div v-else-if="state === 'error'" class="privacy__body" data-testid="profile-privacy-error">
      <p class="privacy__hint" role="alert">{{ t('settings.loadFailedText') }}</p>
      <div>
        <UiButton variant="secondary" @click="load()">{{ t('common.retry') }}</UiButton>
      </div>
    </div>

    <div v-else class="privacy__body">
      <label class="privacy__option">
        <input
          type="checkbox"
          class="privacy__control"
          :checked="privacy.hiddenProfile"
          :aria-describedby="`${id}-hidden-hint`"
          data-testid="hidden-profile"
          @change="save({ hiddenProfile: checked($event) })"
        />
        <span>{{ t('settings.hiddenProfile') }}</span>
      </label>
      <p :id="`${id}-hidden-hint`" class="privacy__hint">{{ t('settings.hiddenProfileHint') }}</p>

      <label class="privacy__option" :class="{ 'privacy__option--off': !privacy.hiddenProfile }">
        <input
          type="checkbox"
          class="privacy__control"
          :checked="privacy.showPostsToEveryone"
          :disabled="!privacy.hiddenProfile"
          :aria-describedby="`${id}-posts-hint`"
          data-testid="show-posts-to-everyone"
          @change="save({ showPostsToEveryone: checked($event) })"
        />
        <span>{{ t('settings.showPostsToEveryone') }}</span>
      </label>
      <p :id="`${id}-posts-hint`" class="privacy__hint">{{ t('settings.showPostsToEveryoneHint') }}</p>
    </div>
  </section>
</template>

<style scoped>
.privacy,
.privacy__body {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
}

.privacy__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.privacy__hint {
  margin: 0 0 var(--space-2);
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.privacy__option {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-height: var(--size-touch);
  cursor: pointer;
}

.privacy__option--off {
  color: var(--color-muted);
  cursor: default;
}

.privacy__control {
  flex: none;
  width: var(--size-icon-sm);
  height: var(--size-icon-sm);
  margin: 0;
  accent-color: var(--color-accent);
}

.privacy__skeleton {
  height: var(--size-touch);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>

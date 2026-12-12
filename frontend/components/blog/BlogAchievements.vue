<script setup lang="ts">
// The showcase of achievements in a personal blog's header (E16-14, FR-PROFILE, ADR-0260): the marks its owner earned by
// their contribution, in the rules' order, each with what it was given for. Free: nothing here is bought or given.
// The states: loading, empty, a failure with «Повторить»; a hidden profile shows nothing (the page is locked anyway).
import { Award } from 'lucide-vue-next'
import { computed } from 'vue'
import UiButton from '../ui/UiButton.vue'
import type { AchievementsState } from '../../api/achievements'
import { locale, t } from '../../i18n'

const props = defineProps<{ state: AchievementsState }>()
defineEmits<{ retry: [] }>()

// A fixed time zone keeps the server and the browser on the same day.
const format = new Intl.DateTimeFormat(locale, {
  day: 'numeric',
  month: 'long',
  year: 'numeric',
  timeZone: 'UTC',
})
const items = computed(() =>
  props.state.status === 'found'
    ? props.state.items.map((item) => ({ ...item, date: format.format(new Date(item.awardedAt)) }))
    : [],
)
</script>

<template>
  <section
    v-if="state.status !== 'hidden'"
    class="achievements"
    aria-labelledby="blog-achievements-title"
    data-testid="blog-achievements"
    :aria-busy="state.status === 'loading' ? 'true' : undefined"
  >
    <h2 id="blog-achievements-title" class="achievements__title">{{ t('achievements.title') }}</h2>
    <div v-if="state.status === 'loading'" data-testid="blog-achievements-loading">
      <span class="visually-hidden" role="status">{{ t('achievements.loading') }}</span>
      <div class="achievements__skeleton" />
    </div>
    <div
      v-else-if="state.status === 'error'"
      class="achievements__error"
      data-testid="blog-achievements-error"
    >
      <p class="achievements__muted">{{ t('achievements.failed') }}</p>
      <UiButton variant="secondary" size="sm" @click="$emit('retry')">{{ t('common.retry') }}</UiButton>
    </div>
    <p v-else-if="items.length === 0" class="achievements__muted" data-testid="blog-achievements-empty">
      {{ t('achievements.empty') }}
    </p>
    <ul v-else class="achievements__list">
      <li v-for="item in items" :key="item.key" class="achievements__item" data-testid="blog-achievement">
        <Award class="achievements__icon" aria-hidden="true" />
        <span class="achievements__text">
          <span class="achievements__name">{{ item.title }}</span>
          <span class="achievements__muted"
            >{{ item.description }} {{ t('achievements.awarded', { date: item.date }) }}</span
          >
        </span>
      </li>
    </ul>
  </section>
</template>

<style scoped>
.achievements {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin-top: var(--space-3);
}

.achievements__title {
  margin: 0;
  font-size: var(--font-size-lg);
}

.achievements__list {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  list-style: none;
}

.achievements__item {
  display: flex;
  align-items: flex-start;
  gap: var(--space-2);
  min-width: 0;
  max-width: 100%;
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border-strong);
  border-radius: var(--radius-md);
}

.achievements__icon {
  flex: none;
  width: var(--size-icon-md);
  height: var(--size-icon-md);
  color: var(--color-accent);
}

.achievements__text {
  display: flex;
  flex-direction: column;
  min-width: 0;
  overflow-wrap: anywhere;
}

.achievements__name {
  font-weight: var(--font-weight-medium);
}

.achievements__muted {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.achievements__error {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  gap: var(--space-2);
}

.achievements__skeleton {
  height: var(--space-16);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>

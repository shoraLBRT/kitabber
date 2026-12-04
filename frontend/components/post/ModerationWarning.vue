<script setup lang="ts">
// The moderation warning over a post (E15-06, ADR-0198): a platform moderator's explanation that the post page and the
// feed card show above the post, to everyone who reads it. The moderator writes it in the admin panel.
import { TriangleAlert } from 'lucide-vue-next'
import { t } from '../../i18n'

defineProps<{ text: string }>()
</script>

<template>
  <aside class="moderation-warning" role="note" data-testid="moderation-warning">
    <TriangleAlert class="moderation-warning__icon" aria-hidden="true" />
    <div class="moderation-warning__content">
      <p class="moderation-warning__title">{{ t('post.moderationWarning') }}</p>
      <p class="moderation-warning__text" dir="auto" data-testid="moderation-warning-text">{{ text }}</p>
    </div>
  </aside>
</template>

<style scoped>
.moderation-warning {
  display: flex;
  gap: var(--space-3);
  align-items: flex-start;
  margin: 0 0 var(--space-3);
  padding: var(--space-3) var(--space-4);
  border-inline-start: var(--space-1) solid var(--color-warning);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-text);
}

.moderation-warning__icon {
  flex: none;
  width: var(--size-icon-md);
  height: var(--size-icon-md);
  color: var(--color-warning);
}

.moderation-warning__content {
  flex: 1;
  min-width: 0;
}

.moderation-warning__title {
  margin: 0;
  font-weight: var(--font-weight-medium);
}

.moderation-warning__text {
  margin: var(--space-1) 0 0;
  white-space: pre-line;
  overflow-wrap: anywhere;
}
</style>

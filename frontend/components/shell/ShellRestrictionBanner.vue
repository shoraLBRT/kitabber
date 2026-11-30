<script setup lang="ts">
// The bar of a banned account (E15-05, FR-MOD, ADR-0171): above the content of the central column while a ban holds —
// «Аккаунт ограничен до …: причина» and what is still open, or «Сообщения закрыты …» for a messaging ban. It is a
// status, so a screen reader says it once without moving the focus.
import { ShieldAlert } from 'lucide-vue-next'
import { restrictionText, type AccountRestriction } from '../../api/restrictions'
import { t } from '../../i18n'

defineProps<{ restrictions: readonly AccountRestriction[] }>()
</script>

<template>
  <div class="shell-restriction" role="status" data-testid="restriction-banner">
    <ShieldAlert class="shell-restriction__icon" aria-hidden="true" />
    <div>
      <p v-for="restriction in restrictions" :key="restriction.kind" class="shell-restriction__line">
        {{ restrictionText(restriction) }}
      </p>
      <p v-if="restrictions.some((r) => r.kind === 'general')" class="shell-restriction__hint">
        {{ t('restrictions.readOnly') }}
      </p>
    </div>
  </div>
</template>

<style scoped>
.shell-restriction {
  display: flex;
  align-items: flex-start;
  gap: var(--space-2);
  margin: 0 0 var(--space-4);
  padding: var(--space-3) var(--space-5);
  border-radius: var(--radius-lg);
  background: var(--color-surface-subtle);
  color: var(--color-text);
  font-size: var(--font-size-sm);
}

.shell-restriction__icon {
  flex-shrink: 0;
  width: var(--space-5);
  height: var(--space-5);
  color: var(--color-warning);
}

.shell-restriction__line {
  margin: 0;
  font-weight: var(--font-weight-medium);
}

.shell-restriction__hint {
  margin: var(--space-1) 0 0;
  color: var(--color-muted);
}

@media (max-width: 639px) {
  .shell-restriction {
    border-radius: 0;
  }
}
</style>

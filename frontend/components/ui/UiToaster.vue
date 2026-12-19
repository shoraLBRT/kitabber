<script setup lang="ts">
// Toast area (FR-UI, E02-04, ADR-0013), mounted once in app.vue. Two live regions exist from the start so screen
// readers announce new toasts: errors in an assertive one (role="alert"), the rest in a polite one (role="status").
// The live regions wrap the lists rather than being them: a role on the <ol> would take its list role away and leave
// each <li> outside a list, which axe reports (#658).
// Bottom-right on the desktop, across the bottom on a phone, over a form pinned there (E09-16, useBottomForm).
import { computed } from 'vue'
import { useBottomFormState } from '../../composables/useBottomForm'
import { useToast } from '../../composables/useToast'
import UiToast from './UiToast.vue'
import { t } from '../../i18n'

const { toasts, dismiss } = useToast()
const { cover } = useBottomFormState()
const errors = computed(() => toasts.filter((toast) => toast.tone === 'error'))
const others = computed(() => toasts.filter((toast) => toast.tone !== 'error'))
</script>

<template>
  <section
    class="ui-toaster"
    :style="cover > 0 ? { bottom: `calc(${cover}px + var(--space-2))` } : undefined"
    :aria-label="t('common.notifications')"
  >
    <div role="status" aria-live="polite" class="ui-toaster__region" data-testid="toasts-polite">
      <ol class="ui-toaster__list">
        <UiToast v-for="toast in others" :key="toast.id" :toast="toast" @dismiss="dismiss" />
      </ol>
    </div>
    <div role="alert" aria-live="assertive" class="ui-toaster__region" data-testid="toasts-assertive">
      <ol class="ui-toaster__list">
        <UiToast v-for="toast in errors" :key="toast.id" :toast="toast" @dismiss="dismiss" />
      </ol>
    </div>
  </section>
</template>

<style scoped>
.ui-toaster {
  position: fixed;
  z-index: 60;
  right: var(--space-4);
  bottom: var(--space-4);
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  width: min(var(--size-aside), calc(100vw - 2 * var(--space-4)));
  pointer-events: none;
}

.ui-toaster__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  list-style: none;
}

/* Below breakpoint.md toasts sit above the bottom bar of the phone shell (docs/ui/README.md, E02-06). */
@media (max-width: 924px) {
  .ui-toaster {
    bottom: calc(
      var(--size-tab-bar) + 2 * var(--space-1) + var(--size-border) + var(--space-2) +
        env(safe-area-inset-bottom)
    );
  }
}

@media (max-width: 639px) {
  .ui-toaster {
    right: var(--space-2);
    left: var(--space-2);
    width: auto;
  }
}
</style>

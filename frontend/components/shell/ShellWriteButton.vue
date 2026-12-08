<script setup lang="ts">
// Floating "Написать" button of the phone shell (E02-06, docs/spec.md section 5, docs/ui/README.md): a round
// --color-accent button above the bottom bar with a --space-4 gap, shown below breakpoint.sm (640 px). From 640 px
// up "Написать" stays in the header. Keeps clear of the safe areas. With `quick` it opens the quick post instead
// (E05-29, ADR-0055: `write`); the link to the full editor stays its address, for a page still without scripts.
import { computed } from 'vue'
import { PenLine } from 'lucide-vue-next'
import { writePath } from '../../utils/navigation'
import { t } from '../../i18n'

// `locked` (E15-05, ADR-0171): a general ban holds; the button is closed, with the explanation as its title.
// `raised` (#591, ADR-0229): pixels the banner «В приложение» takes under the button. A transform, so that the button
// making way is not a layout shift.
const props = defineProps<{ quick?: boolean; locked?: string | null; raised?: number }>()
const emit = defineEmits<{ write: [] }>()
const place = computed(() => (props.raised ? { transform: `translateY(-${props.raised}px)` } : undefined))

function onQuick(event: MouseEvent) {
  if (event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return
  event.preventDefault()
  emit('write')
}
</script>

<template>
  <button
    v-if="locked"
    type="button"
    class="write-button write-button--locked"
    :aria-label="t('common.write')"
    :title="locked"
    disabled
    :style="place"
    data-testid="write-button"
  >
    <PenLine class="write-button__icon" aria-hidden="true" />
  </button>
  <a
    v-else-if="quick"
    :href="writePath"
    class="write-button"
    :aria-label="t('common.write')"
    aria-haspopup="dialog"
    :style="place"
    data-testid="write-button"
    @click="onQuick"
  >
    <PenLine class="write-button__icon" aria-hidden="true" />
  </a>
  <NuxtLink
    v-else
    :to="writePath"
    class="write-button"
    :aria-label="t('common.write')"
    :style="place"
    data-testid="write-button"
  >
    <PenLine class="write-button__icon" aria-hidden="true" />
  </NuxtLink>
</template>

<style scoped>
.write-button {
  position: fixed;
  right: calc(var(--space-4) + env(safe-area-inset-right));
  bottom: calc(
    var(--size-tab-bar) + 2 * var(--space-1) + var(--size-border) + var(--space-4) +
      env(safe-area-inset-bottom)
  );
  z-index: 11;
  display: none;
  align-items: center;
  justify-content: center;
  width: var(--space-12);
  height: var(--space-12);
  border-radius: var(--radius-full);
  background: var(--color-accent);
  color: var(--color-on-accent);
  box-shadow: 0 var(--space-1) var(--space-3) var(--color-shadow);
}

.write-button--locked {
  border: 0;
  opacity: 0.5;
  cursor: not-allowed;
}

.write-button:hover {
  background: var(--color-accent-hover);
  color: var(--color-on-accent);
}

.write-button__icon {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

@media (max-width: 639px) {
  .write-button {
    display: inline-flex;
  }
}
</style>

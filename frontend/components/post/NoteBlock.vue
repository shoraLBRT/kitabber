<script setup lang="ts">
// A callout, a warning or a spoiler of a post (E05-17, ADR-0147, docs/ui/post.md). «Врезка» and «Предупреждение» are
// an `aside` with a Lucide icon (info, triangle-alert) and the text, on the subtle surface with a line on the start side
// in the accent or the warning colour: the colours of brand/tokens, whose text contrast is checked in both themes.
// «Спойлер» is a button with `aria-expanded`; its text is not in the DOM until the reader presses it (v-if), so neither
// find-in-page nor the accessibility tree has it, in the feed as on the post page. It stays only in the page's data for
// hydration, which find-in-page does not search. A second press hides it again.
import { computed, ref, useId } from 'vue'
import { Eye, EyeOff, Info, TriangleAlert } from 'lucide-vue-next'
import { t } from '../../i18n'

const props = defineProps<{ note: 'callout' | 'warning' | 'spoiler'; html: string }>()

const open = ref(false)
const contentId = useId()

const label = computed(() => t(`post.${props.note}`))
</script>

<!-- eslint-disable vue/no-v-html -- the text is cleaned by cleanInlineHtml (ADR-0023, ADR-0045) -->
<template>
  <div
    v-if="note === 'spoiler'"
    class="note note--spoiler"
    :class="{ 'note--open': open }"
    data-testid="post-block-spoiler"
    :data-state="open ? 'open' : 'closed'"
  >
    <button
      type="button"
      class="note__toggle"
      :aria-expanded="open"
      :aria-controls="contentId"
      data-testid="spoiler-toggle"
      @click="open = !open"
    >
      <component :is="open ? Eye : EyeOff" class="note__icon" aria-hidden="true" />
      <span>{{ open ? t('post.spoilerHide') : t('post.spoilerShow') }}</span>
    </button>
    <div :id="contentId" class="note__body">
      <p v-if="open" class="note__text" dir="auto" data-testid="spoiler-text" v-html="html" />
    </div>
  </div>
  <aside v-else class="note" :class="`note--${note}`" :aria-label="label" :data-testid="`post-block-${note}`">
    <component :is="note === 'warning' ? TriangleAlert : Info" class="note__icon" aria-hidden="true" />
    <p class="note__text" dir="auto" v-html="html" />
  </aside>
</template>

<style scoped>
.note {
  display: flex;
  gap: var(--space-3);
  align-items: flex-start;
  margin: 0;
  padding: var(--space-3) var(--space-4);
  border-inline-start: var(--space-1) solid var(--color-accent);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
  color: var(--color-text);
}

.note--warning {
  border-inline-start-color: var(--color-warning);
}

.note__icon {
  flex: none;
  width: var(--size-icon-md);
  height: var(--size-icon-md);
  color: var(--color-accent);
}

.note--warning .note__icon {
  color: var(--color-warning);
}

.note__text {
  flex: 1;
  min-width: 0;
  margin: 0;
  overflow-wrap: anywhere;
}

/* The spoiler: a dashed box, the button on top, the text under it once opened. */
.note--spoiler {
  flex-direction: column;
  gap: var(--space-2);
  border: var(--size-border) dashed var(--color-border-strong);
}

.note__toggle {
  display: inline-flex;
  gap: var(--space-2);
  align-items: center;
  min-height: var(--size-touch);
  padding: 0;
  border: 0;
  background: none;
  color: var(--color-accent);
  font: inherit;
  font-weight: var(--font-weight-bold);
  cursor: pointer;
}

.note__toggle:hover {
  color: var(--color-accent-hover);
}

.note__toggle:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--space-1);
  border-radius: var(--radius-sm);
}

.note__toggle .note__icon {
  color: inherit;
}

.note__body:empty {
  display: none;
}
</style>

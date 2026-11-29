<script setup lang="ts">
// A formula on the post page (E05-26, ADR-0151). The site's server drew it with KaTeX into MathML before the answer
// left it (api/client.ts, utils/formula-render.ts), so the page shows it as it comes, with no script: the browser draws
// MathML itself. A wide formula scrolls inside the block, the page does not move sideways. A source that does not parse
// (or a drawing that is missing) is shown as its LaTeX in `<code>`, escaped by Vue, under a neutral note.
import { t } from '../../i18n'

defineProps<{ latex: string; html: string }>()
</script>

<!-- eslint-disable vue/no-v-html -- KaTeX's MathML, drawn on the site's server with trust off (ADR-0151) -->
<template>
  <figure
    v-if="html !== ''"
    class="formula-block"
    data-testid="post-block-formula"
    data-formula="drawn"
    tabindex="0"
    :aria-label="t('post.formula')"
  >
    <div class="formula-block__math" dir="ltr" v-html="html" />
  </figure>
  <figure
    v-else
    class="formula-block formula-block--failed"
    data-testid="post-block-formula"
    data-formula="failed"
  >
    <figcaption class="formula-block__note">{{ t('post.formulaFailed') }}</figcaption>
    <code class="formula-block__source" dir="ltr" data-testid="formula-source">{{ latex }}</code>
  </figure>
</template>

<style scoped>
.formula-block {
  margin: 0;
  min-width: 0;
  overflow-x: auto;
  padding-block: var(--space-2);
}

.formula-block:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

.formula-block__math {
  font-size: var(--font-size-lg);
}

.formula-block__math :deep(math) {
  margin: 0;
}

.formula-block--failed {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  padding: var(--space-2);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}

.formula-block__note {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.formula-block__source {
  font-family: var(--font-family-mono);
  white-space: pre-wrap;
  overflow-wrap: anywhere;
}
</style>

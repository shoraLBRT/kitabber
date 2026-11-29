<script setup lang="ts">
// A big number of a post (E05-19, ADR-0159, docs/ui/post.md): one paragraph with the value in large type on the accent
// colour and its caption on the line under it, so a screen reader reads «42 % рост за год» as one sentence. The value
// is plain text; the caption is inline HTML cleaned by cleanInlineHtml (ADR-0023). A long value or caption wraps and
// never widens the page on a phone (390 px).
defineProps<{ value: string; caption: string }>()
</script>

<!-- eslint-disable vue/no-v-html -- the caption is cleaned by cleanInlineHtml (ADR-0023, ADR-0045) -->
<template>
  <p class="number" data-testid="post-block-number">
    <strong class="number__value" dir="auto" data-testid="number-value">{{ value }}</strong>
    <span v-if="caption" class="number__caption" dir="auto" v-html="caption" />
  </p>
</template>

<style scoped>
.number {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  padding-inline-start: var(--space-4);
  border-inline-start: var(--space-1) solid var(--color-accent);
  overflow-wrap: anywhere;
}

.number__value {
  color: var(--color-accent);
  font-size: var(--font-size-3xl);
  font-weight: var(--font-weight-bold);
  line-height: var(--line-height-tight);
  letter-spacing: var(--letter-spacing-tight);
}

.number__caption {
  color: var(--color-muted);
  font-size: var(--font-size-md);
  line-height: var(--line-height-normal);
}
</style>

<script setup lang="ts">
// A table of a post (E05-28, ADR-0153, docs/ui/post.md): a real `<table>`, the heading row in `<thead>` of
// `<th scope="col">` when the author marked it. It is in a container that scrolls sideways, so a wide table on a phone
// (390 px) scrolls inside the block and never the page; the container is a named region that takes focus, so the
// keyboard scrolls it with the arrows. Cells are inline HTML cleaned by cleanInlineHtml (ADR-0023, ADR-0045).
import { computed } from 'vue'
import { t } from '../../i18n'

const props = defineProps<{ headings: boolean; rows: string[][] }>()

const head = computed(() => (props.headings ? (props.rows[0] ?? null) : null))
const body = computed(() => (props.headings ? props.rows.slice(1) : props.rows))
</script>

<!-- eslint-disable vue/no-v-html -- the cells are cleaned by cleanInlineHtml (ADR-0023, ADR-0045) -->
<template>
  <div
    class="table-block"
    data-testid="post-block-table"
    role="region"
    tabindex="0"
    :aria-label="t('post.tableScroll')"
  >
    <table class="table-block__table">
      <thead v-if="head">
        <tr>
          <th v-for="(cell, c) in head" :key="c" scope="col" dir="auto" v-html="cell" />
        </tr>
      </thead>
      <tbody v-if="body.length > 0">
        <tr v-for="(row, r) in body" :key="r">
          <td v-for="(cell, c) in row" :key="c" dir="auto" v-html="cell" />
        </tr>
      </tbody>
    </table>
  </div>
</template>

<style scoped>
.table-block {
  min-width: 0;
  max-width: 100%;
  overflow-x: auto;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
}

.table-block:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: 0;
}

.table-block__table {
  width: 100%;
  border-collapse: collapse;
  font-size: var(--font-size-md);
}

.table-block__table th,
.table-block__table td {
  min-width: calc(var(--size-touch) * 2);
  max-width: calc(var(--size-touch) * 7);
  padding: var(--space-2) var(--space-3);
  border: var(--size-border) solid var(--color-border);
  text-align: start;
  vertical-align: top;
  overflow-wrap: break-word;
}

.table-block__table tr > :first-child {
  border-inline-start: 0;
}

.table-block__table tr > :last-child {
  border-inline-end: 0;
}

.table-block__table thead tr:first-child > *,
.table-block__table tbody:first-child tr:first-child > * {
  border-block-start: 0;
}

.table-block__table tbody tr:last-child > * {
  border-block-end: 0;
}

.table-block__table th {
  background: var(--color-surface-subtle);
  font-weight: var(--font-weight-medium);
}
</style>

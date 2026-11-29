<script setup lang="ts">
// The table of contents of a long read (E07-15, ADR-0154, docs/ui/post.md): a `nav` «Оглавление» with the post's H2
// and H3 headings in order, an H3 set in under its H2; a link leads to the heading's anchor and the current section is
// marked `aria-current="location"`. On a wide screen it stands in the shell's right column, on a narrower one it is the
// content of the sheet the action panel opens; `go` lets the sheet close before the page scrolls.
import type { TocEntry } from '../../utils/post-toc'
import { t } from '../../i18n'

defineProps<{ entries: TocEntry[]; active: string | null; heading?: boolean }>()
const emit = defineEmits<{ go: [id: string] }>()

function go(event: MouseEvent, id: string) {
  // A modified click opens the anchor as a link does.
  if (event.ctrlKey || event.metaKey || event.shiftKey || event.button !== 0) return
  event.preventDefault()
  emit('go', id)
}
</script>

<template>
  <nav class="post-toc" :aria-label="t('post.toc')" data-testid="post-toc">
    <h2 v-if="heading" class="post-toc__title">{{ t('post.toc') }}</h2>
    <ol class="post-toc__list">
      <li
        v-for="entry in entries"
        :key="entry.id"
        :class="['post-toc__item', { 'post-toc__item--sub': entry.level === 3 }]"
      >
        <a
          :href="`#${entry.id}`"
          :class="['post-toc__link', { 'post-toc__link--active': entry.id === active }]"
          :aria-current="entry.id === active ? 'location' : undefined"
          dir="auto"
          data-testid="post-toc-link"
          @click="go($event, entry.id)"
          >{{ entry.text }}</a
        >
      </li>
    </ol>
  </nav>
</template>

<style scoped>
.post-toc {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  min-width: 0;
}

.post-toc__title {
  margin: 0;
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-bold);
}

.post-toc__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  padding: 0;
  list-style: none;
}

.post-toc__item--sub {
  padding-inline-start: var(--space-4);
}

.post-toc__link {
  display: block;
  padding: var(--space-1) var(--space-2);
  border-inline-start: calc(2 * var(--size-border)) solid transparent;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-decoration: none;
  overflow-wrap: anywhere;
}

.post-toc__link:hover {
  color: var(--color-text);
  text-decoration: underline;
}

.post-toc__link--active {
  border-inline-start-color: var(--color-accent);
  color: var(--color-text);
  font-weight: var(--font-weight-medium);
}
</style>

<script setup lang="ts">
// A person's card of a post (E05-19, ADR-0159, docs/ui/post.md): a `figure` with the round photo and, in its
// `figcaption`, the name and the caption, so the card's accessible name is the person's. The photo is an upload of the
// author served by the site's own image links (PostView.images); it is decorative next to the name (`alt=""`). Without
// a photo the card shows the name's first letter in a circle, hidden from screen readers. A long name or caption wraps
// and never widens the page on a phone (390 px). The caption is inline HTML cleaned by cleanInlineHtml (ADR-0023).
import { computed } from 'vue'
import UiImage from '../ui/UiImage.vue'
import type { ImagePreview, ImageSource } from '../../types/ui'

const props = withDefaults(
  defineProps<{
    name: string
    caption: string
    sources?: readonly ImageSource[]
    preview?: ImagePreview | null
  }>(),
  { sources: () => [], preview: null },
)

const initial = computed(() => Array.from(props.name.trim())[0]?.toLocaleUpperCase('ru') ?? '')
</script>

<!-- eslint-disable vue/no-v-html -- the caption is cleaned by cleanInlineHtml (ADR-0023, ADR-0045) -->
<template>
  <figure class="person" data-testid="post-block-person">
    <UiImage
      v-if="props.sources.length > 0"
      class="person__photo"
      :sources="props.sources"
      :preview="props.preview"
      sizes="128px"
      :width="1"
      :height="1"
      alt=""
      data-testid="person-photo"
    />
    <span v-else class="person__photo person__initial" aria-hidden="true">{{ initial }}</span>
    <figcaption class="person__text">
      <span class="person__name" dir="auto" data-testid="person-name">{{ props.name }}</span>
      <span v-if="props.caption" class="person__caption" dir="auto" v-html="props.caption" />
    </figcaption>
  </figure>
</template>

<style scoped>
.person {
  display: flex;
  gap: var(--space-4);
  align-items: center;
  margin: 0;
  padding: var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
  color: var(--color-text);
}

.person__photo {
  flex: none;
  width: var(--space-16);
  height: var(--space-16);
  border-radius: var(--radius-full);
  object-fit: cover;
}

.person__initial {
  display: flex;
  align-items: center;
  justify-content: center;
  background: var(--color-surface-subtle);
  color: var(--color-muted);
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.person__text {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
  overflow-wrap: anywhere;
}

.person__name {
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
  line-height: var(--line-height-tight);
}

.person__caption {
  color: var(--color-muted);
  font-size: var(--font-size-md);
  line-height: var(--line-height-normal);
}
</style>

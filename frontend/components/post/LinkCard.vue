<script setup lang="ts">
// A link card of a post (E05-13, ADR-0144, docs/ui/post.md): the page's picture, site, title and description as the
// server read them, the whole card one link out of the site. The picture is the author's copy in the storage, served
// by the site's own image links (PostView.images): the reader's browser never asks the third-party site for anything.
// A link without a card is a plain address. Every link out is `target="_blank"` with
// `rel="noopener noreferrer nofollow ugc"`: the opened page gets no hold on this one, no referrer and no ranking.
import { computed } from 'vue'
import UiImage from '../ui/UiImage.vue'
import type { ImagePreview, ImageSource } from '../../types/ui'

const props = withDefaults(
  defineProps<{
    url: string
    host: string
    title: string
    description: string
    siteName: string
    sources?: readonly ImageSource[]
    preview?: ImagePreview | null
  }>(),
  { sources: () => [], preview: null },
)

const isCard = computed(
  () => props.title !== '' || props.description !== '' || props.siteName !== '' || props.sources.length > 0,
)
</script>

<template>
  <a
    v-if="isCard"
    class="link-card"
    :href="props.url"
    target="_blank"
    rel="noopener noreferrer nofollow ugc"
    data-card="true"
  >
    <UiImage
      v-if="props.sources.length > 0"
      class="link-card__image"
      :sources="props.sources"
      :preview="props.preview"
      sizes="(min-width: 720px) 680px, 100vw"
      :width="1200"
      :height="630"
      alt=""
      data-testid="link-card-image"
    />
    <span class="link-card__text">
      <span class="link-card__site">{{ props.siteName || props.host }}</span>
      <span class="link-card__title" dir="auto">{{ props.title || props.url }}</span>
      <span v-if="props.description" class="link-card__description" dir="auto">{{ props.description }}</span>
    </span>
  </a>
  <p v-else class="link-card__plain">
    <a
      :href="props.url"
      target="_blank"
      rel="noopener noreferrer nofollow ugc"
      data-testid="link-card-plain"
      >{{ props.url }}</a
    >
  </p>
</template>

<style scoped>
.link-card {
  display: flex;
  flex-direction: column;
  overflow: hidden;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  color: inherit;
  text-decoration: none;
}

.link-card:hover .link-card__title {
  text-decoration: underline;
}

.link-card__text {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  padding: var(--space-3) var(--space-4);
  overflow-wrap: anywhere;
}

.link-card__site {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.link-card__title {
  font-weight: var(--font-weight-medium);
}

.link-card__description {
  display: -webkit-box;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 3;
  line-clamp: 3;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.link-card__plain {
  margin: 0;
  overflow-wrap: anywhere;
}
</style>

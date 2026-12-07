<script setup lang="ts">
// The card of a post embedded in another one (E05-20, ADR-0160, docs/ui/post.md): the embedded post as the server
// drew it for this reader (PostView.embeddedPosts) — the cover or first picture, the author with the avatar, the date,
// the title and the beginning of the text — the whole card one link to the post. It never shows the embedded post's
// own embeds: only its excerpt. A post without a card is deleted; an unpublished one, or one the reader may not see,
// is a placeholder with the reason, never a link.
import { computed } from 'vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiImage from '../ui/UiImage.vue'
import type { components } from '../../api/schema'
import { blogTitle } from '../../api/profiles'
import { postPath, postSegment } from '../../api/posts'
import { locale, t } from '../../i18n'

type EmbeddedPost = components['schemas']['EmbeddedPostView']

const props = withDefaults(
  defineProps<{
    card?: EmbeddedPost | null
    /** How wide the picture is drawn, for the browser's choice of a source; the width of the post by default. */
    imageSizes?: string
  }>(),
  { card: null, imageSizes: '(min-width: 720px) 680px, 100vw' },
)

const dateFormat = new Intl.DateTimeFormat(locale, { day: 'numeric', month: 'long', year: 'numeric' })

const shown = computed(() => (props.card?.state === 'shown' ? props.card : null))

const placeholder = computed(() =>
  props.card?.state === 'unpublished'
    ? t('post.embeddedUnpublished')
    : props.card?.state === 'hidden'
      ? t('post.embeddedHidden')
      : t('post.embeddedDeleted'),
)

const path = computed(() => {
  const card = shown.value
  if (!card) return ''
  const post = { id: card.id, slug: card.slug ?? null }
  return card.blog ? postPath(card.blog, post) : `/u/-/${postSegment(post)}`
})

const authorName = computed(() => (shown.value?.author ? blogTitle(shown.value.author) : t('common.author')))
const date = computed(() =>
  shown.value?.publishedAt ? dateFormat.format(new Date(shown.value.publishedAt)) : '',
)
const topic = computed(() => (shown.value?.blog?.type === 'topic' ? blogTitle(shown.value.blog) : ''))
</script>

<template>
  <NuxtLink v-if="shown" :to="path" class="embedded-post" data-testid="post-block-embedded-post">
    <UiImage
      v-if="shown.image"
      class="embedded-post__image"
      :sources="shown.image.sources"
      :preview="shown.image.preview"
      :sizes="imageSizes"
      :width="1200"
      :height="630"
      alt=""
      data-testid="embedded-post-image"
    />
    <span class="embedded-post__text">
      <span class="embedded-post__meta">
        <UiAvatar :name="authorName" :sources="shown.author?.avatarSources ?? []" size="sm" decorative />
        <span class="embedded-post__author" dir="auto" data-testid="embedded-post-author">{{
          authorName
        }}</span>
        <span v-if="topic" class="embedded-post__muted" dir="auto">· {{ topic }}</span>
        <time v-if="shown.publishedAt" class="embedded-post__muted" :datetime="shown.publishedAt"
          >· {{ date }}</time
        >
      </span>
      <span v-if="shown.title" class="embedded-post__title" dir="auto" data-testid="embedded-post-title">{{
        shown.title
      }}</span>
      <span v-if="shown.excerpt" class="embedded-post__excerpt" dir="auto">{{ shown.excerpt }}</span>
    </span>
  </NuxtLink>
  <p
    v-else
    class="embedded-post embedded-post--gone"
    role="note"
    data-testid="post-block-embedded-post-placeholder"
  >
    {{ placeholder }}
  </p>
</template>

<style scoped>
.embedded-post {
  display: flex;
  flex-direction: column;
  min-width: 0;
  margin: 0;
  overflow: hidden;
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-md);
  color: inherit;
  text-decoration: none;
}

.embedded-post:hover .embedded-post__title {
  text-decoration: underline;
}

.embedded-post__text {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
  padding: var(--space-3) var(--space-4);
  overflow-wrap: anywhere;
}

.embedded-post__meta {
  display: flex;
  flex-wrap: wrap;
  gap: var(--space-2);
  align-items: center;
  font-size: var(--font-size-sm);
}

.embedded-post__author {
  font-weight: var(--font-weight-medium);
}

.embedded-post__muted {
  color: var(--color-muted);
}

.embedded-post__title {
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.embedded-post__excerpt {
  display: -webkit-box;
  overflow: hidden;
  -webkit-box-orient: vertical;
  -webkit-line-clamp: 3;
  line-clamp: 3;
  color: var(--color-muted);
}

.embedded-post--gone {
  padding: var(--space-3) var(--space-4);
  background: var(--color-surface-subtle);
  color: var(--color-muted);
}
</style>

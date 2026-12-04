<script setup lang="ts">
// The widget «Материалы редакции» (E08-11, FR-FEED, ADR-0196) above «Популярное» and «Свежее» on a desktop and on a
// phone: the materials of the platform the editorial staff marked in the admin panel, each one link to the post — its
// title and the name of its blog. Only a list that has materials is shown: while it loads, when it fails and when there
// are none, there is nothing above the feed.
import type { EditorialState } from '../../composables/useEditorialFeed'
import { feedItemPath, type FeedPost } from '../../api/feeds'
import { blogTitle } from '../../api/profiles'
import { t } from '../../i18n'
import { isolateRtlText } from '../../utils/bidi'

defineProps<{
  state: EditorialState
  posts: readonly FeedPost[]
}>()
</script>

<template>
  <section
    v-if="state === 'ready' && posts.length > 0"
    class="editorial-widget"
    aria-labelledby="editorial-widget-title"
    data-testid="editorial-widget"
  >
    <h2 id="editorial-widget-title" class="editorial-widget__title">{{ t('feed.editorialWidget') }}</h2>
    <ol class="editorial-widget__list">
      <li v-for="item in posts" :key="item.post.id" class="editorial-widget__item">
        <NuxtLink :to="feedItemPath(item)" class="editorial-widget__link" data-testid="editorial-widget-post">
          <span class="editorial-widget__post" dir="auto">{{
            isolateRtlText(item.post.title ?? t('feed.editorialUntitled'))
          }}</span>
          <span v-if="item.topic ?? item.author" class="editorial-widget__blog" dir="auto">{{
            isolateRtlText(blogTitle((item.topic ?? item.author)!))
          }}</span>
        </NuxtLink>
      </li>
    </ol>
  </section>
</template>

<style scoped>
.editorial-widget {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  padding: var(--space-5);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}

.editorial-widget__title {
  margin: 0;
  font-size: var(--font-size-md);
  font-weight: var(--font-weight-bold);
}

.editorial-widget__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  margin: 0;
  padding: 0;
  list-style: none;
}

.editorial-widget__item {
  min-width: 0;
}

.editorial-widget__link {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  min-width: 0;
  padding: var(--space-2);
  border-radius: var(--radius-md);
  color: var(--color-text);
  text-decoration: none;
}

.editorial-widget__link:hover {
  background: var(--color-surface-subtle);
}

.editorial-widget__link:hover .editorial-widget__post {
  text-decoration: underline;
}

.editorial-widget__post {
  font-weight: var(--font-weight-medium);
  overflow-wrap: anywhere;
}

.editorial-widget__blog {
  overflow: hidden;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
  text-overflow: ellipsis;
  white-space: nowrap;
}

@media (max-width: 639px) {
  .editorial-widget {
    padding: var(--space-4);
    border-radius: 0;
  }
}
</style>

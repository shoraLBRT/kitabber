<script setup lang="ts">
// The blogs of the widget «Интересные блоги» (E14-07, ADR-0233): the avatar and the name are one link to the blog, the
// rating of the month says why it is here, and «Подписаться» is the button of the feed cards (ADR-0227), so the widget,
// the cards and the blog's header change together.
import SubscribeButton from './SubscribeButton.vue'
import UiAvatar from '../ui/UiAvatar.vue'
import type { InterestingBlog } from '../../api/interesting-blogs'
import { subsitePath } from '../../api/posts'
import { blogTitle } from '../../api/profiles'
import type { BlogSubscriptions } from '../../composables/useBlogSubscriptions'
import { formatNumber, t } from '../../i18n'

defineProps<{ blogs: readonly InterestingBlog[]; subscriptions: BlogSubscriptions | null }>()
</script>

<template>
  <ul class="interesting-blogs" data-testid="interesting-blogs">
    <li v-for="blog in blogs" :key="blog.id" class="interesting-blog" data-testid="interesting-blog">
      <NuxtLink :to="subsitePath({ ...blog, type: 'personal' })" class="interesting-blog__link">
        <UiAvatar :name="blogTitle(blog)" :sources="blog.avatarSources" size="sm" decorative />
        <span class="interesting-blog__text">
          <span
            class="interesting-blog__name"
            :title="blogTitle(blog)"
            dir="auto"
            data-testid="interesting-blog-name"
            >{{ blogTitle(blog) }}</span
          >
          <span class="interesting-blog__rating">{{
            t('blogRating.score', { rating: formatNumber(blog.rating) })
          }}</span>
        </span>
      </NuxtLink>
      <SubscribeButton
        v-if="subscriptions"
        :blog="blog"
        :subscriptions="subscriptions"
        quiet
        data-testid="interesting-blog-subscribe"
      />
    </li>
  </ul>
</template>

<style scoped>
.interesting-blogs {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  margin: 0;
  padding: 0;
  list-style: none;
}

.interesting-blog {
  display: flex;
  align-items: center;
  gap: var(--space-1);
  min-width: 0;
}

.interesting-blog__link {
  display: flex;
  flex: 1;
  align-items: center;
  gap: var(--space-2);
  min-width: 0;
  border-radius: var(--radius-md);
  color: var(--color-text);
  text-decoration: none;
}

.interesting-blog__link:hover .interesting-blog__name {
  text-decoration: underline;
}

.interesting-blog__text {
  display: flex;
  flex-direction: column;
  min-width: 0;
}

/* A long name is cut, not wrapped: the button keeps its place. */
.interesting-blog__name {
  overflow: hidden;
  font-size: var(--font-size-sm);
  font-weight: var(--font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}

.interesting-blog__rating {
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}
</style>

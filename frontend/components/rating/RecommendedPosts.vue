<script setup lang="ts">
// The recommended posts of the section «Рейтинг» (E14-06, FR-SEARCH, ADR-0221): what the list is made from with the link to
// the published rules (/recommendations), then a card per post (EmbeddedPostCard, ADR-0160) and under it the topic or blog of
// the post with «Подписаться» / «Вы подписаны». The states of docs/ui/README.md: skeletons while loading, a quiet text when
// there is nothing, an error with «Повторить». RecommendedPostsSection.vue holds the state.
import { useId } from 'vue'
import EmbeddedPostCard from '../post/EmbeddedPostCard.vue'
import UiButton from '../ui/UiButton.vue'
import UiState from '../ui/UiState.vue'
import { subsitePath } from '../../api/posts'
import { blogTitle } from '../../api/profiles'
import type { RecommendedPostsLookup } from '../../api/recommended-posts'
import { t } from '../../i18n'

withDefaults(
  defineProps<{
    state: { status: 'loading' } | RecommendedPostsLookup
    /** The blogs and topics whose subscription is being changed: their buttons wait. */
    busy?: readonly string[]
  }>(),
  { busy: () => [] },
)
const emit = defineEmits<{ retry: []; toggle: [blog: { id: string; subscribed: boolean }] }>()

const id = useId()
</script>

<template>
  <section class="rating-list" :aria-labelledby="id" data-testid="recommended-posts">
    <h2 :id="id" class="rating-list__title">{{ t('recommendedPosts.title') }}</h2>
    <p
      v-if="state.status === 'found' && state.list.items.length > 0"
      class="rating-list__hint"
      data-testid="recommended-posts-hint"
    >
      {{ t(state.list.personal ? 'recommendedPosts.personal' : 'recommendedPosts.popular') }}
    </p>
    <p class="rating-list__hint">
      <NuxtLink to="/recommendations" class="recommended__rules" data-testid="recommended-posts-rules">{{
        t('recommendedPosts.rules')
      }}</NuxtLink>
    </p>

    <div
      v-if="state.status === 'loading'"
      class="recommended__list"
      aria-busy="true"
      data-testid="recommended-posts-loading"
    >
      <span class="visually-hidden" role="status">{{ t('recommendedPosts.loading') }}</span>
      <div v-for="row in 4" :key="row" class="recommended__skeleton" />
    </div>

    <UiState v-else-if="state.status === 'error'" tone="error">
      {{ t('recommendedPosts.failed') }}
      <template #actions>
        <UiButton
          variant="secondary"
          size="sm"
          data-testid="recommended-posts-retry"
          @click="emit('retry')"
          >{{ t('common.retry') }}</UiButton
        >
      </template>
    </UiState>

    <UiState v-else-if="state.list.items.length === 0" data-testid="recommended-posts-empty">{{
      t('recommendedPosts.empty')
    }}</UiState>

    <ol v-else class="recommended__list" :aria-labelledby="id">
      <li
        v-for="{ post, subscribed } in state.list.items"
        :key="post.id"
        class="recommended__row"
        data-testid="recommended-post"
      >
        <EmbeddedPostCard :card="post" />
        <div v-if="post.blog" class="recommended__blog">
          <NuxtLink
            :to="subsitePath(post.blog)"
            class="recommended__name"
            dir="auto"
            data-testid="recommended-post-blog"
            >{{ blogTitle(post.blog) }}</NuxtLink
          >
          <UiButton
            :variant="subscribed ? 'secondary' : 'primary'"
            size="sm"
            :aria-pressed="subscribed ? 'true' : 'false'"
            :busy="busy.includes(post.blog.id)"
            data-testid="recommended-post-subscribe"
            @click="emit('toggle', { id: post.blog.id, subscribed })"
          >
            {{ subscribed ? t('subscription.subscribed') : t('subscription.subscribe') }}
          </UiButton>
        </div>
      </li>
    </ol>
  </section>
</template>

<style scoped src="./rating-list.css"></style>
<style scoped>
.recommended__rules {
  color: var(--color-accent);
}

.recommended__list {
  display: flex;
  flex-direction: column;
  gap: var(--space-5);
  margin: 0;
  padding: 0;
  list-style: none;
}

.recommended__row {
  display: flex;
  flex-direction: column;
  gap: var(--space-2);
  min-width: 0;
}

.recommended__blog {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  min-width: 0;
}

.recommended__name {
  display: block;
  min-width: 0;
  overflow: hidden;
  color: inherit;
  font-weight: var(--font-weight-medium);
  line-height: var(--size-touch);
  text-decoration: none;
  text-overflow: ellipsis;
  white-space: nowrap;
}

.recommended__name:hover {
  text-decoration: underline;
}

.recommended__skeleton {
  height: calc(var(--space-16) * 2);
  border-radius: var(--radius-md);
  background: var(--color-surface-subtle);
}
</style>

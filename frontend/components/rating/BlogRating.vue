<script setup lang="ts">
// The top of blogs of the section «Рейтинг» (E14-04, FR-SEARCH, ADR-0206): the switch of the period, then a row per blog
// with its place, the change of place since the period before, the rating it gathered and «Подписаться» / «Вы подписаны»
// (none on the reader's own blog). The change is a sign and a number, in words for a screen reader, never colour alone.
// «Показать ещё» reads the next page. The states of docs/ui/README.md: skeletons while loading, a quiet text when the
// period is empty, an error with «Повторить». BlogRatingSection.vue holds the state.
import { useId } from 'vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import {
  placeChange,
  ratingPath,
  ratingPeriods,
  type RatedBlog,
  type RatingPeriod,
} from '../../api/blog-rating'
import { subsitePath } from '../../api/posts'
import { blogTitle } from '../../api/profiles'
import { formatNumber, t } from '../../i18n'

export type BlogRatingState =
  { status: 'loading' } | { status: 'error' } | { status: 'found'; blogs: RatedBlog[]; hasMore: boolean }

withDefaults(
  defineProps<{
    period: RatingPeriod
    state: BlogRatingState
    loadingMore?: boolean
    moreFailed?: boolean
    /** The rows whose subscription is being changed: their buttons wait. */
    busy?: readonly string[]
  }>(),
  { loadingMore: false, moreFailed: false, busy: () => [] },
)
const emit = defineEmits<{ retry: []; more: []; toggle: [blog: RatedBlog] }>()

const id = useId()

function changeSign(blog: RatedBlog): string {
  const change = placeChange(blog)
  if (change.kind === 'up') return `▲ ${change.by}`
  if (change.kind === 'down') return `▼ ${change.by}`
  return change.kind === 'same' ? '—' : t('blogRating.new')
}

function changeText(blog: RatedBlog): string {
  const change = placeChange(blog)
  if (change.kind === 'up') return t('blogRating.up', { count: change.by })
  if (change.kind === 'down') return t('blogRating.down', { count: change.by })
  return change.kind === 'same' ? t('blogRating.same') : t('blogRating.newLong')
}
</script>

<template>
  <section class="blog-rating" :aria-labelledby="id" data-testid="blog-rating">
    <h2 :id="id" class="blog-rating__title">{{ t('blogRating.title') }}</h2>
    <nav class="blog-rating__periods" :aria-label="t('blogRating.period')" data-testid="blog-rating-periods">
      <NuxtLink
        v-for="item in ratingPeriods"
        :key="item"
        :to="ratingPath(item)"
        class="blog-rating__period"
        :aria-current="item === period ? 'page' : undefined"
        :data-period="item"
        >{{ t(`blogRating.periods.${item}`) }}</NuxtLink
      >
    </nav>
    <p class="blog-rating__hint">{{ t(`blogRating.hints.${period}`) }}</p>

    <div v-if="state.status === 'loading'" aria-busy="true" data-testid="blog-rating-loading">
      <span class="visually-hidden" role="status">{{ t('blogRating.loading') }}</span>
      <div v-for="row in 5" :key="row" class="blog-rating__row">
        <UiSkeleton shape="avatar" size="md" />
        <span class="blog-rating__text"><UiSkeleton width="50%" /></span>
      </div>
    </div>

    <UiState v-else-if="state.status === 'error'" tone="error">
      {{ t('blogRating.failed') }}
      <template #actions>
        <UiButton variant="secondary" size="sm" data-testid="blog-rating-retry" @click="emit('retry')">{{
          t('common.retry')
        }}</UiButton>
      </template>
    </UiState>

    <UiState v-else-if="state.blogs.length === 0 && !state.hasMore" data-testid="blog-rating-empty">{{
      t('blogRating.empty')
    }}</UiState>

    <template v-else>
      <ol class="blog-rating__items" :aria-labelledby="id">
        <li v-for="blog in state.blogs" :key="blog.id" class="blog-rating__row" data-testid="rated-blog">
          <span class="blog-rating__standing">
            <span class="blog-rating__place" data-testid="rated-blog-place">{{ blog.place }}</span>
            <span
              class="blog-rating__change"
              :data-change="placeChange(blog).kind"
              :title="changeText(blog)"
              data-testid="rated-blog-change"
            >
              <span aria-hidden="true">{{ changeSign(blog) }}</span>
              <span class="visually-hidden">{{ changeText(blog) }}</span>
            </span>
          </span>
          <NuxtLink :to="subsitePath({ ...blog, type: 'personal' })" class="blog-rating__link">
            <UiAvatar :name="blogTitle(blog)" :sources="blog.avatarSources" size="md" decorative />
            <span class="blog-rating__text">
              <span class="blog-rating__name" data-testid="rated-blog-name">{{ blogTitle(blog) }}</span>
              <span class="blog-rating__score" data-testid="rated-blog-score">{{
                t('blogRating.score', { rating: formatNumber(blog.rating) })
              }}</span>
            </span>
          </NuxtLink>
          <UiButton
            v-if="!blog.own"
            :variant="blog.subscribed ? 'secondary' : 'primary'"
            size="sm"
            :aria-pressed="blog.subscribed ? 'true' : 'false'"
            :disabled="busy.includes(blog.id)"
            data-testid="rated-blog-subscribe"
            @click="emit('toggle', blog)"
          >
            {{ blog.subscribed ? t('subscription.subscribed') : t('subscription.subscribe') }}
          </UiButton>
        </li>
      </ol>
      <p v-if="moreFailed" class="blog-rating__hint" role="alert">{{ t('blogRating.moreFailed') }}</p>
      <UiButton
        v-if="state.hasMore"
        variant="secondary"
        :loading="loadingMore"
        data-testid="blog-rating-more"
        @click="emit('more')"
        >{{ moreFailed ? t('common.retry') : t('blogRating.more') }}</UiButton
      >
    </template>
  </section>
</template>

<style scoped>
.blog-rating {
  display: flex;
  flex-direction: column;
  gap: var(--space-3);
  min-width: 0;
  padding: var(--space-4);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}

.blog-rating__title {
  margin: 0;
  font-size: var(--font-size-lg);
  font-weight: var(--font-weight-bold);
}

.blog-rating__periods {
  display: flex;
  gap: var(--space-4);
}

.blog-rating__period {
  display: inline-flex;
  align-items: center;
  min-height: var(--size-touch);
  border-bottom: var(--size-focus-ring) solid transparent;
  color: var(--color-muted);
  font-weight: var(--font-weight-medium);
  text-decoration: none;
}

.blog-rating__period:hover {
  color: var(--color-text);
}

.blog-rating__period[aria-current='page'] {
  border-bottom-color: var(--color-accent);
  color: var(--color-text);
}

.blog-rating__hint,
.blog-rating__score {
  margin: 0;
  color: var(--color-muted);
  font-size: var(--font-size-sm);
}

.blog-rating__items {
  display: flex;
  flex-direction: column;
  margin: 0;
  padding: 0;
  list-style: none;
}

.blog-rating__row {
  display: flex;
  align-items: center;
  gap: var(--space-3);
  min-width: 0;
  padding: var(--space-2) 0;
}

.blog-rating__standing {
  display: flex;
  flex: none;
  flex-direction: column;
  align-items: center;
  min-width: var(--size-touch);
}

.blog-rating__place {
  font-weight: var(--font-weight-bold);
}

.blog-rating__change {
  color: var(--color-muted);
  font-size: var(--font-size-xs);
  white-space: nowrap;
}

.blog-rating__change[data-change='up'] {
  color: var(--color-success);
}

.blog-rating__change[data-change='down'] {
  color: var(--color-danger);
}

.blog-rating__link {
  display: flex;
  flex: 1;
  align-items: center;
  gap: var(--space-3);
  min-width: 0;
  color: inherit;
  text-decoration: none;
}

.blog-rating__text {
  display: flex;
  flex: 1;
  flex-direction: column;
  min-width: 0;
}

.blog-rating__name {
  overflow: hidden;
  font-weight: var(--font-weight-medium);
  text-overflow: ellipsis;
  white-space: nowrap;
}
</style>

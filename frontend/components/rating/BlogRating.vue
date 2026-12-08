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
  <section class="rating-list" :aria-labelledby="id" data-testid="blog-rating">
    <h2 :id="id" class="rating-list__title">{{ t('blogRating.title') }}</h2>
    <nav class="rating-list__switch" :aria-label="t('blogRating.period')" data-testid="blog-rating-periods">
      <NuxtLink
        v-for="item in ratingPeriods"
        :key="item"
        :to="ratingPath(item)"
        class="rating-list__choice"
        :aria-current="item === period ? 'page' : undefined"
        :data-period="item"
        >{{ t(`blogRating.periods.${item}`) }}</NuxtLink
      >
    </nav>
    <p class="rating-list__hint">{{ t(`blogRating.hints.${period}`) }}</p>

    <div v-if="state.status === 'loading'" aria-busy="true" data-testid="blog-rating-loading">
      <span class="visually-hidden" role="status">{{ t('blogRating.loading') }}</span>
      <div v-for="row in 5" :key="row" class="rating-list__row">
        <UiSkeleton shape="avatar" size="md" />
        <span class="rating-list__text"><UiSkeleton width="50%" /></span>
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
      <ol class="rating-list__items" :aria-labelledby="id">
        <li v-for="blog in state.blogs" :key="blog.id" class="rating-list__row" data-testid="rated-blog">
          <span class="rating-list__standing">
            <span class="rating-list__place" data-testid="rated-blog-place">{{ blog.place }}</span>
            <span
              class="rating-list__change"
              :data-change="placeChange(blog).kind"
              :title="changeText(blog)"
              data-testid="rated-blog-change"
            >
              <span aria-hidden="true">{{ changeSign(blog) }}</span>
              <span class="visually-hidden">{{ changeText(blog) }}</span>
            </span>
          </span>
          <NuxtLink :to="subsitePath({ ...blog, type: 'personal' })" class="rating-list__link">
            <UiAvatar :name="blogTitle(blog)" :sources="blog.avatarSources" size="md" decorative />
            <span class="rating-list__text">
              <span class="rating-list__name" data-testid="rated-blog-name">{{ blogTitle(blog) }}</span>
              <span class="rating-list__score" data-testid="rated-blog-score">{{
                t('blogRating.score', { rating: formatNumber(blog.rating) })
              }}</span>
            </span>
          </NuxtLink>
          <UiButton
            v-if="!blog.own"
            :variant="blog.subscribed ? 'secondary' : 'primary'"
            size="sm"
            :aria-pressed="blog.subscribed ? 'true' : 'false'"
            :busy="busy.includes(blog.id)"
            data-testid="rated-blog-subscribe"
            @click="emit('toggle', blog)"
          >
            {{ blog.subscribed ? t('subscription.subscribed') : t('subscription.subscribe') }}
          </UiButton>
        </li>
      </ol>
      <p v-if="moreFailed" class="rating-list__hint" role="alert">{{ t('blogRating.moreFailed') }}</p>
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

<style scoped src="./rating-list.css"></style>

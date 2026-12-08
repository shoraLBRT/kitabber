<script setup lang="ts">
// The topics of the section «Рейтинг» (E14-05, FR-SEARCH, ADR-0220): the switch of the order, then a row per topic with its
// subscribers, its posts of the last 30 days and «Подписаться» / «Вы подписаны». «Показать ещё» reads the next page. The
// states of docs/ui/README.md: skeletons while loading, a quiet text when there are no topics, an error with «Повторить».
// TopicRatingSection.vue holds the state.
import { useId } from 'vue'
import UiAvatar from '../ui/UiAvatar.vue'
import UiButton from '../ui/UiButton.vue'
import UiSkeleton from '../ui/UiSkeleton.vue'
import UiState from '../ui/UiState.vue'
import { compactCount } from '../../api/subscriptions'
import { topicOrders, topicRatingPath } from '../../api/topic-rating'
import type { TopicCard, TopicOrder } from '../../api/topics'
import { t } from '../../i18n'

export type TopicRatingState =
  { status: 'loading' } | { status: 'error' } | { status: 'found'; topics: TopicCard[]; hasMore: boolean }

withDefaults(
  defineProps<{
    order: TopicOrder
    state: TopicRatingState
    loadingMore?: boolean
    moreFailed?: boolean
    /** The rows whose subscription is being changed: their buttons wait. */
    busy?: readonly string[]
  }>(),
  { loadingMore: false, moreFailed: false, busy: () => [] },
)
const emit = defineEmits<{ retry: []; more: []; toggle: [topic: TopicCard] }>()

const id = useId()

const counted = (key: 'subscription.subscribers' | 'topicRating.posts', count: number) =>
  t(key, { count, shown: compactCount(count) })
</script>

<template>
  <section class="rating-list" :aria-labelledby="id" data-testid="topic-rating">
    <h2 :id="id" class="rating-list__title">{{ t('topicRating.title') }}</h2>
    <nav class="rating-list__switch" :aria-label="t('topicRating.order')" data-testid="topic-rating-orders">
      <NuxtLink
        v-for="item in topicOrders"
        :key="item"
        :to="topicRatingPath(item)"
        class="rating-list__choice"
        :aria-current="item === order ? 'page' : undefined"
        >{{ t(`topicRating.orders.${item}`) }}</NuxtLink
      >
    </nav>
    <p class="rating-list__hint">{{ t(`topicRating.hints.${order}`) }}</p>

    <div v-if="state.status === 'loading'" aria-busy="true" data-testid="topic-rating-loading">
      <span class="visually-hidden" role="status">{{ t('topicRating.loading') }}</span>
      <div v-for="row in 5" :key="row" class="rating-list__row">
        <UiSkeleton shape="avatar" size="md" />
        <span class="rating-list__text"><UiSkeleton width="50%" /></span>
      </div>
    </div>

    <UiState v-else-if="state.status === 'error'" tone="error">
      {{ t('topicRating.failed') }}
      <template #actions>
        <UiButton variant="secondary" size="sm" data-testid="topic-rating-retry" @click="emit('retry')">{{
          t('common.retry')
        }}</UiButton>
      </template>
    </UiState>

    <UiState v-else-if="state.topics.length === 0 && !state.hasMore" data-testid="topic-rating-empty">{{
      t('topicRating.empty')
    }}</UiState>

    <template v-else>
      <ol class="rating-list__items" :aria-labelledby="id">
        <li v-for="topic in state.topics" :key="topic.id" class="rating-list__row" data-testid="rated-topic">
          <NuxtLink :to="`/${topic.nickname}`" class="rating-list__link">
            <UiAvatar :name="topic.name" size="md" decorative />
            <span class="rating-list__text">
              <span class="rating-list__name" data-testid="rated-topic-name">{{ topic.name }}</span>
              <span class="rating-list__score" data-testid="rated-topic-subscribers">{{
                counted('subscription.subscribers', topic.subscriberCount)
              }}</span>
              <span class="rating-list__score" data-testid="rated-topic-posts">{{
                counted('topicRating.posts', topic.recentPostCount)
              }}</span>
            </span>
          </NuxtLink>
          <UiButton
            :variant="topic.subscribed ? 'secondary' : 'primary'"
            size="sm"
            :aria-pressed="topic.subscribed ? 'true' : 'false'"
            :busy="busy.includes(topic.id)"
            data-testid="rated-topic-subscribe"
            @click="emit('toggle', topic)"
          >
            {{ topic.subscribed ? t('subscription.subscribed') : t('subscription.subscribe') }}
          </UiButton>
        </li>
      </ol>
      <p v-if="moreFailed" class="rating-list__hint" role="alert">{{ t('topicRating.moreFailed') }}</p>
      <UiButton
        v-if="state.hasMore"
        variant="secondary"
        :loading="loadingMore"
        data-testid="topic-rating-more"
        @click="emit('more')"
        >{{ moreFailed ? t('common.retry') : t('topicRating.more') }}</UiButton
      >
    </template>
  </section>
</template>

<style scoped src="./rating-list.css"></style>

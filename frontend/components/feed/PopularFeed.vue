<script setup lang="ts">
// The feed «Популярное» (E08-05a, FR-FEED, docs/ui/feed.md, ADR-0222): the published posts by hotness, in the order of
// the API (ADR-0086). Two addresses show it: `/popular` always, and `/` unless the person chose another home feed
// (ADR-0110). The first page is rendered on the server, later ones load as the reader scrolls, «назад» from a post comes
// back to the same place (useFeed, ADR-0051); a post whose score moved it onto the next page is not shown twice. The feed
// is public, so the browser asks the API directly. «Показать новые» belongs to «Свежее», where the order is by time
// (ADR-0108); here a pull on a phone reads the feed again (ADR-0111).
import EditorialWidget from './EditorialWidget.vue'
import FeedView from './FeedView.vue'
import PullToRefresh from './PullToRefresh.vue'
import QuickPost from './QuickPost.vue'
import TopPeriodSwitch from './TopPeriodSwitch.vue'
import { loadPopularFeed } from '../../api/feeds'
import { t } from '../../i18n'

/** The address the feed is shown at: each keeps its own data, so going from one to the other is a new visit. */
const props = defineProps<{ name: 'home' | 'popular' }>()

const { $api } = useNuxtApp()
// Above the feed, the widget «Материалы редакции» when there are materials (E08-11, ADR-0196).
const editorial = useEditorialFeed()

const { state, loadingMore, moreFailed, loadMore, retry } = await useFeed(props.name, (cursor) =>
  loadPopularFeed($api, cursor),
)
</script>

<template>
  <PullToRefresh :refresh="retry">
    <div class="popular-feed">
      <EditorialWidget :state="editorial.state.value" :posts="editorial.posts.value" />
      <QuickPost class="popular-feed__quick-post" />
      <h1 class="popular-feed__title">{{ t('nav.popular') }}</h1>
      <TopPeriodSwitch current="hot" />
      <FeedView
        :label="t('nav.popular')"
        :state="state"
        :loading-more="loadingMore"
        :more-failed="moreFailed"
        :empty-text="t('feed.popularEmpty')"
        @retry="retry()"
        @more="loadMore()"
      >
        <template #empty-actions>
          <NuxtLink to="/new" class="popular-feed__fresh" data-testid="popular-fresh">{{
            t('feed.topFresh')
          }}</NuxtLink>
        </template>
      </FeedView>
    </div>
  </PullToRefresh>
</template>

<style scoped>
.popular-feed {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
}

.popular-feed__title {
  margin: 0;
  padding: 0 var(--space-5);
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.popular-feed__fresh {
  color: var(--color-accent);
  font-weight: var(--font-weight-medium);
}

@media (max-width: 639px) {
  .popular-feed__quick-post {
    display: none;
  }
}
</style>

<script setup lang="ts">
// «Просмотренные» (E08-10, FR-FEED, ADR-0195) at `/viewed`: the published posts the person opened, the latest opening
// first, page by page like the other feeds (useFeed, ADR-0051). The history is the person's own: the first page is read
// on the site's server and later ones through it (server/routes/bff/viewed-feed.get.ts, ADR-0018), and «Очистить
// историю» erases it after a confirmation. A guest is asked to sign in (the sign-in window, ADR-0032).
import FeedView from '~/components/feed/FeedView.vue'
import ViewedHistoryClear from '~/components/feed/ViewedHistoryClear.vue'
import UiButton from '~/components/ui/UiButton.vue'
import UiState from '~/components/ui/UiState.vue'
import { loadViewedFeed, type FeedLookup } from '~/api/feeds'
import { t } from '../i18n'

useHead({ title: t('nav.viewed') })

const account = useAccount()
const authWindow = useAuthWindow()
const { $api } = useNuxtApp()

function load(cursor?: string | null): Promise<FeedLookup> {
  if (import.meta.server) return loadViewedFeed($api, cursor)
  return $fetch<FeedLookup>('/bff/viewed-feed', { query: cursor ? { cursor } : {} }).catch(
    (): FeedLookup => ({
      status: 'error',
    }),
  )
}

function signIn() {
  authWindow.value = { open: true, mode: 'sign-in' }
}

const feed = account.value.signedIn ? await useFeed('viewed', load) : null
const hasPosts = computed(() => feed?.state.value.status === 'found' && feed.state.value.posts.length > 0)
</script>

<template>
  <section class="viewed" aria-labelledby="viewed-title" data-testid="viewed">
    <header class="viewed__header">
      <h1 id="viewed-title" class="viewed__title">{{ t('nav.viewed') }}</h1>
      <ViewedHistoryClear v-if="hasPosts" @cleared="feed?.retry()" />
    </header>
    <template v-if="feed">
      <p class="viewed__hint">{{ t('feed.viewedHint') }}</p>
      <FeedView
        :label="t('nav.viewed')"
        :state="feed.state.value"
        :loading-more="feed.loadingMore.value"
        :more-failed="feed.moreFailed.value"
        :empty-text="t('feed.viewedEmpty')"
        @retry="feed.retry()"
        @more="feed.loadMore()"
      />
    </template>
    <UiState v-else data-testid="viewed-guest">
      {{ t('feed.viewedGuest') }}
      <template #actions>
        <UiButton @click="signIn()">{{ t('common.signIn') }}</UiButton>
      </template>
    </UiState>
  </section>
</template>

<style scoped>
.viewed {
  display: flex;
  flex-direction: column;
  gap: var(--space-4);
}

.viewed__header {
  display: flex;
  flex-wrap: wrap;
  align-items: center;
  justify-content: space-between;
  gap: var(--space-3);
  padding: 0 var(--space-5);
}

.viewed__title {
  margin: 0;
  font-size: var(--font-size-xl);
  font-weight: var(--font-weight-bold);
}

.viewed__hint {
  margin: 0;
  padding: 0 var(--space-5);
  color: var(--color-muted);
}
</style>

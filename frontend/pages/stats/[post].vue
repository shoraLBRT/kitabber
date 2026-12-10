<script setup lang="ts">
// The statistics of a post (E16-19, FR-STATS, ADR-0251) at `/stats/<post id>`: the author opens them from the «…» menu
// of their published post. Only the author and the co-author see them; the numbers are read through the site's server
// (server/routes/bff/post-stats.get.ts, ADR-0018) in the browser, so the page itself holds nothing of the author. A
// guest is asked to sign in (the sign-in window, ADR-0032). It is closed to search engines (utils/indexing.ts).
import PostStats from '~/components/stats/PostStats.vue'
import UiButton from '~/components/ui/UiButton.vue'
import UiState from '~/components/ui/UiState.vue'
import { postStatsApi } from '~/api/post-stats'
import { t } from '../../i18n'

definePageMeta({ path: '/stats/:post([0-9a-fA-F-]{36})' })

useHead({ title: t('stats.title') })

const route = useRoute()
const account = useAccount()
const authWindow = useAuthWindow()
const api = postStatsApi()
const postId = computed(() => String(route.params.post))

function signIn() {
  authWindow.value = { open: true, mode: 'sign-in' }
}
</script>

<template>
  <div class="stats-page">
    <ClientOnly>
      <PostStats v-if="account.signedIn" :key="postId" :post-id="postId" :api="api" />
      <UiState v-else data-testid="stats-guest" :title="t('stats.title')" heading="h1">
        {{ t('stats.guest') }}
        <template #actions>
          <UiButton @click="signIn()">{{ t('common.signIn') }}</UiButton>
        </template>
      </UiState>
    </ClientOnly>
  </div>
</template>

<style scoped>
.stats-page {
  min-width: 0;
}
</style>

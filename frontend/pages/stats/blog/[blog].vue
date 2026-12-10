<script setup lang="ts">
// The statistics of a blog or a topic (E16-20, FR-STATS, ADR-0252) at `/stats/blog/<blog id>`: the owner opens them
// with «Статистика» on their blog's page or from the management of their topic. Only the owner sees them; the numbers
// are read through the site's server (server/routes/bff/blog-stats.get.ts, ADR-0018) in the browser, so the page itself
// holds nothing of the owner. A guest is asked to sign in (the sign-in window, ADR-0032). It is closed to search
// engines (utils/indexing.ts).
import BlogStats from '~/components/stats/BlogStats.vue'
import UiButton from '~/components/ui/UiButton.vue'
import UiState from '~/components/ui/UiState.vue'
import { blogStatsApi } from '~/api/blog-stats'
import { t } from '../../../i18n'

definePageMeta({ path: '/stats/blog/:blog([0-9a-fA-F-]{36})' })

useHead({ title: t('blogStats.title') })

const route = useRoute()
const account = useAccount()
const authWindow = useAuthWindow()
const api = blogStatsApi()
const blogId = computed(() => String(route.params.blog))

function signIn() {
  authWindow.value = { open: true, mode: 'sign-in' }
}
</script>

<template>
  <div class="stats-page">
    <ClientOnly>
      <BlogStats v-if="account.signedIn" :key="blogId" :blog-id="blogId" :api="api" />
      <UiState v-else data-testid="stats-guest" :title="t('blogStats.title')" heading="h1">
        {{ t('blogStats.guest') }}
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

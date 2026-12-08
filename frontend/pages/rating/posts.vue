<script setup lang="ts">
// The recommended posts of the section «Рейтинг» at /rating/posts (E14-06, FR-SEARCH, ADR-0221). The list is the reader's
// own, so the page is closed to search engines (utils/indexing.ts). The search field leads to the results at /rating?q=
// (ADR-0124).
import RatingShell from '~/components/rating/RatingShell.vue'
import RecommendedPostsSection from '~/components/rating/RecommendedPostsSection.vue'
import { t } from '~/i18n'

const router = useRouter()

useHead({ title: t('recommendedPosts.title') })
</script>

<template>
  <RatingShell
    :heading="t('recommendedPosts.title')"
    section="posts"
    @search="(q) => router.push({ path: '/rating', query: { q } })"
  >
    <RecommendedPostsSection />
  </RatingShell>
</template>

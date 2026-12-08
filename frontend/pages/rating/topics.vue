<script setup lang="ts">
// The topics of the section «Рейтинг» at /rating/topics (E14-05, FR-SEARCH, ADR-0220), by subscribers or, with
// ?order=activity, by the posts of the last 30 days. The search field leads to the results at /rating?q= (ADR-0124).
import { computed } from 'vue'
import RatingShell from '~/components/rating/RatingShell.vue'
import TopicRatingSection from '~/components/rating/TopicRatingSection.vue'
import { topicOrderOf } from '~/api/topic-rating'
import { t } from '~/i18n'

const route = useRoute()
const router = useRouter()
const order = computed(() => topicOrderOf(route.query.order))

useHead({ title: t('topicRating.pageTitle') })
</script>

<template>
  <RatingShell
    :heading="t('topicRating.pageTitle')"
    section="topics"
    @search="(q) => router.push({ path: '/rating', query: { q } })"
  >
    <TopicRatingSection :order="order" />
  </RatingShell>
</template>

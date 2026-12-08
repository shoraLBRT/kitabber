<script setup lang="ts">
// The state of the recommended posts (E14-06, ADR-0221): read in the browser through the site's own server, because the list
// is the reader's own. «Подписаться» changes every row of that blog or topic; the list itself is chosen again on the next
// visit, so the rows do not move under the hand. RecommendedPosts.vue shows it.
import { onMounted, ref } from 'vue'
import RecommendedPosts from './RecommendedPosts.vue'
import {
  fetchRecommendedPosts,
  withBlogSubscription,
  type RecommendedPostsLookup,
} from '~/api/recommended-posts'

const state = ref<{ status: 'loading' } | RecommendedPostsLookup>({ status: 'loading' })

async function load() {
  state.value = { status: 'loading' }
  state.value = await fetchRecommendedPosts()
}

function mark(blogId: string, subscribed: boolean) {
  if (state.value.status !== 'found') return
  const { list } = state.value
  state.value = {
    status: 'found',
    list: { ...list, items: withBlogSubscription(list.items, blogId, subscribed) },
  }
}

const { busy, toggle } = useRowSubscriptions(mark, (id) => `subscribe-recommended:${id}`)

onMounted(load)
</script>

<template>
  <RecommendedPosts :state="state" :busy="busy" @retry="load()" @toggle="toggle" />
</template>

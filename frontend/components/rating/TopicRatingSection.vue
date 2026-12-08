<script setup lang="ts">
// The state of the topics of the section «Рейтинг» (E14-05, ADR-0220): read in the browser through the site's own server,
// because the rows depend on the reader's subscriptions; read again when the order changes, and an answer to an older
// question is dropped. The numbers may change between two pages, so a topic already shown is not added again.
// TopicRating.vue shows it.
import { onMounted, ref, watch } from 'vue'
import TopicRating, { type TopicRatingState } from './TopicRating.vue'
import { fetchTopicRating, withSubscription } from '~/api/topic-rating'
import { appendTopics, type TopicOrder } from '~/api/topics'

const props = defineProps<{ order: TopicOrder }>()

const state = ref<TopicRatingState>({ status: 'loading' })
const loadingMore = ref(false)
const moreFailed = ref(false)
let cursor: string | null = null
let asked = 0

async function load() {
  const mine = ++asked
  state.value = { status: 'loading' }
  loadingMore.value = false
  moreFailed.value = false
  const lookup = await fetchTopicRating(props.order)
  if (mine !== asked) return
  if (lookup.status === 'error') {
    state.value = { status: 'error' }
    return
  }
  cursor = lookup.page.nextCursor
  state.value = { status: 'found', topics: lookup.page.items, hasMore: cursor !== null }
}

async function more() {
  if (loadingMore.value || !cursor) return
  const mine = asked
  loadingMore.value = true
  const lookup = await fetchTopicRating(props.order, cursor)
  if (mine !== asked || state.value.status !== 'found') return
  loadingMore.value = false
  moreFailed.value = lookup.status === 'error'
  if (lookup.status === 'error') return
  cursor = lookup.page.nextCursor
  state.value = {
    status: 'found',
    topics: appendTopics(state.value.topics, lookup.page),
    hasMore: cursor !== null,
  }
}

function mark(id: string, subscribed: boolean) {
  if (state.value.status !== 'found') return
  state.value = {
    ...state.value,
    topics: state.value.topics.map((topic) =>
      topic.id === id ? withSubscription(topic, subscribed) : topic,
    ),
  }
}

const { busy, toggle } = useRowSubscriptions(mark, (id) => `subscribe-topic-rating:${id}`)

onMounted(load)
watch(() => props.order, load)
</script>

<template>
  <TopicRating
    :order="order"
    :state="state"
    :loading-more="loadingMore"
    :more-failed="moreFailed"
    :busy="busy"
    @retry="load()"
    @more="more()"
    @toggle="toggle"
  />
</template>

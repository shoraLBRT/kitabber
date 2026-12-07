<script setup lang="ts">
// The state of the top of blogs (E14-04, ADR-0206): read in the browser through the site's own server, because the rows
// depend on the reader's subscriptions and black list; read again when the period changes, and an answer to an older
// question is dropped. BlogRating.vue shows it.
import { onMounted, ref, watch } from 'vue'
import BlogRating, { type BlogRatingState } from './BlogRating.vue'
import { fetchBlogRating, type RatingPeriod } from '~/api/blog-rating'
import { appendFound } from '~/api/search'

const props = defineProps<{ period: RatingPeriod }>()

const state = ref<BlogRatingState>({ status: 'loading' })
const loadingMore = ref(false)
const moreFailed = ref(false)
let cursor: string | null = null
let asked = 0

async function load() {
  const mine = ++asked
  state.value = { status: 'loading' }
  loadingMore.value = false
  moreFailed.value = false
  const lookup = await fetchBlogRating(props.period)
  if (mine !== asked) return
  if (lookup.status === 'error') {
    state.value = { status: 'error' }
    return
  }
  cursor = lookup.page.nextCursor
  state.value = { status: 'found', blogs: lookup.page.items, hasMore: cursor !== null }
}

async function more() {
  if (loadingMore.value || !cursor) return
  const mine = asked
  loadingMore.value = true
  const lookup = await fetchBlogRating(props.period, cursor)
  if (mine !== asked || state.value.status !== 'found') return
  loadingMore.value = false
  moreFailed.value = lookup.status === 'error'
  if (lookup.status === 'error') return
  cursor = lookup.page.nextCursor
  state.value = {
    status: 'found',
    blogs: appendFound(state.value.blogs, lookup.page.items),
    hasMore: cursor !== null,
  }
}

function mark(id: string, subscribed: boolean) {
  if (state.value.status !== 'found') return
  state.value = {
    ...state.value,
    blogs: state.value.blogs.map((blog) => (blog.id === id ? { ...blog, subscribed } : blog)),
  }
}

const { busy, toggle } = useRowSubscriptions(mark, (id) => `subscribe-rating:${id}`)

onMounted(load)
watch(() => props.period, load)
</script>

<template>
  <BlogRating
    :period="period"
    :state="state"
    :loading-more="loadingMore"
    :more-failed="moreFailed"
    :busy="busy"
    @retry="load()"
    @more="more()"
    @toggle="toggle"
  />
</template>

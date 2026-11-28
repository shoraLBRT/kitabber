<script setup lang="ts">
// The posts of a personal blog on its «Посты» tab (E04-02, E04-07, ADR-0082, ADR-0126): GET /api/v1/feeds/blogs/{id},
// the post its author pinned first with the «Закреплено» mark, then the others newest first; the first page on the
// server and the next ones as the reader scrolls (useFeed, ADR-0051). The feed is public, so the browser asks the API
// directly. An empty blog shows the tab's empty state (BlogTabEmpty), with «Написать первый пост» for its owner.
import BlogTabEmpty from './BlogTabEmpty.vue'
import FeedView from '../feed/FeedView.vue'
import { loadBlogFeed } from '../../api/feeds'
import { t } from '../../i18n'

const props = defineProps<{ blogId: string; owner: boolean }>()

const { $api } = useNuxtApp()

const { state, loadingMore, moreFailed, loadMore, retry } = await useFeed(`blog:${props.blogId}`, (cursor) =>
  loadBlogFeed($api, props.blogId, cursor),
)
</script>

<template>
  <BlogTabEmpty v-if="state.status === 'found' && state.posts.length === 0" tab="posts" :owner="owner" />
  <FeedView
    v-else
    :label="t('blog.posts')"
    :state="state"
    :loading-more="loadingMore"
    :more-failed="moreFailed"
    @retry="retry()"
    @more="loadMore()"
  />
</template>

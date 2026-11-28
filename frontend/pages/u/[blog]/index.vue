<script setup lang="ts">
// The «Посты» tab of a blog (E04-02, E04-07): the blog's posts with the pinned one first (BlogFeed). The feed is read
// again when the reader blocks or unblocks the owner.
import BlogFeed from '~/components/blog/BlogFeed.vue'

defineProps<{ owner?: boolean; blogId?: string; blocked?: boolean }>()
</script>

<template>
  <BlogFeed
    v-if="blogId"
    :key="`${blogId}:${blocked ? 'blocked' : 'shown'}`"
    :blog-id="blogId"
    :owner="Boolean(owner)"
  />
</template>

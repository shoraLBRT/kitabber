<script setup lang="ts">
// The home page (docs/ui/feed.md): the feed «Популярное» (E08-05a, PopularFeed), the same as at /popular. A signed-in
// person who chose another feed for the home page in «Ленты» (E08-13, ADR-0110) is sent to it: «Свежее» at /new, «Моя
// лента» at /my; the menu still leads to every feed.
import PopularFeed from '~/components/feed/PopularFeed.vue'
import { homeFeedPath, ownPreferences, type Preferences } from '~/api/preferences'

const account = useAccount()
// The feed chosen for the home page; someone on the way to it does not read this one.
let home: string | null = null
if (account.value.signedIn) {
  const { $api } = useNuxtApp()
  const saved = import.meta.server
    ? await ownPreferences($api)
    : await $fetch<Preferences>('/bff/preferences').catch(() => null)
  home = homeFeedPath(saved)
  if (home) await navigateTo(home, { replace: true, redirectCode: 302 })
}
</script>

<template>
  <PopularFeed v-if="!home" name="home" />
</template>

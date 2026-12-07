<script setup lang="ts">
import { cookieSettingsPath } from './utils/navigation'
import { isClosedPage } from './utils/indexing'
import { bookmarksKey, useBookmarks } from './composables/useBookmarks'

const route = useRoute()

// One store of the person's bookmarks for every page (E10-07, ADR-0113): a bookmark put on a post's page shows on its
// feed card back in the feed without another read.
provide(bookmarksKey, useBookmarks())

// The closed pages (the person's sections, sign-in, the editor, search…) ask search engines not to index them (E17-01,
// ADR-0207); a hidden blog and a post guests cannot read ask for it on their own pages.
useSeoMeta({ robots: () => (isClosedPage(route.path, route.query) ? 'noindex' : undefined) })
</script>

<template>
  <NuxtLayout>
    <NuxtPage />
  </NuxtLayout>
  <UiToaster />
  <AuthWindowHost />
  <FeedQuickPostSheet />
  <!-- The cookie banner (E02-13, ADR-0066); the cookie settings page asks the same question itself. -->
  <!-- The preview of a post (E05-23) is framed by the editor, where the banner has been shown already. -->
  <ShellCookieBanner v-if="route.path !== cookieSettingsPath && !route.meta.preview" />
</template>

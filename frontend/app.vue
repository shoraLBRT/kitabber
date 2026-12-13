<script lang="ts">
import { deferHydration } from './utils/deferred-hydration'
import ShellCookieBannerPart from './components/shell/ShellCookieBanner.vue'

// The cookie banner comes alive after the page, in a task of its own (#689, ADR-0264). The toasts, the sign-in window
// and the quick post are not deferred: a press elsewhere opens them, and opened before their hydration they would no
// longer match what the server drew.
const ShellCookieBanner = deferHydration(ShellCookieBannerPart)
</script>

<script setup lang="ts">
import { cookieSettingsPath } from './utils/navigation'
import { canonicalPath, isClosedPage } from './utils/indexing'
import { canonicalUrl } from './utils/share'
import { themeColorMeta } from './utils/web-manifest'
import { bookmarksKey, useBookmarks } from './composables/useBookmarks'
import { blogSubscriptionsKey, useBlogSubscriptions } from './composables/useBlogSubscriptions'

const route = useRoute()

// The colour of the phone's status bar and of the installed app's title bar (E17-03, ADR-0209) follows the theme.
const { theme } = useTheme()
useHead(() => ({ meta: themeColorMeta(theme.value) }))

// One store of the person's bookmarks for every page (E10-07, ADR-0113): a bookmark put on a post's page shows on its
// feed card back in the feed without another read.
provide(bookmarksKey, useBookmarks())

// The same for «Подписаться» on the cards and in a post's header (E11-03a, ADR-0227).
provide(blogSubscriptionsKey, useBlogSubscriptions())

// The closed pages (the person's sections, sign-in, the editor, search…) ask search engines not to index them (E17-01,
// ADR-0207); a hidden blog and a post guests cannot read ask for it on their own pages.
const closed = computed(() => isClosedPage(route.path, route.query))
useSeoMeta({ robots: () => (closed.value ? 'noindex' : undefined) })

// One canonical address per open page (E17-02, ADR-0208): its own path on the site's own origin, without the query. The
// pages of posts, blogs, topics and tags send any other path to theirs with 301, so the path here is the canonical one;
// «Популярное» at /popular names the home page (canonicalPath).
const origin = useSiteOrigin()
useHead(() => ({
  link: closed.value ? [] : [{ rel: 'canonical', href: canonicalUrl(canonicalPath(route.path), origin) }],
}))
</script>

<template>
  <NuxtLayout>
    <NuxtPage />
  </NuxtLayout>
  <ShellRouteAnnouncer />
  <UiToaster />
  <AuthWindowHost />
  <FeedQuickPostSheet />
  <!-- The cookie banner (E02-13, ADR-0066); the cookie settings page asks the same question itself. -->
  <!-- The preview of a post (E05-23) is framed by the editor, where the banner has been shown already. -->
  <ShellCookieBanner v-if="route.path !== cookieSettingsPath && !route.meta.preview" />
</template>

<script setup lang="ts">
// Default layout: the shell (E02-05 desktop, E02-06 phone: bottom bar and floating "Написать" below 925 px).
// Signed in (E18-02), the shell shows the account menu; the name and avatar come with the profile (#33).
import NotificationList from '~/components/notifications/NotificationList.vue'
import SettingsNav from '~/components/settings/SettingsNav.vue'
import { notificationsApi } from '~/api/notifications'
import ShellSearch from '~/components/shell/ShellSearch.vue'
import { searchApi, searchResultsPath } from '~/api/search'
import PopularCommentList from '~/components/comments/PopularCommentList.vue'
import InterestingBlogList from '~/components/blog/InterestingBlogList.vue'
import { asideQuery } from '~/composables/useMediaQuery'
import { useNotificationChanges } from '~/composables/useUnreadNotifications'
import { useMessageChanges } from '~/composables/useUnreadMessages'
import PostToc from '~/components/post/PostToc.vue'
import { goToHeading, postTocKey, type PostTocSlot } from '~/utils/post-toc'
import { t } from '~/i18n'
import ShellAsidePart from '~/components/shell/ShellAside.vue'
import { deferHydration } from '~/utils/deferred-hydration'

const route = useRoute()
const user = useShellUser()
// A guest's «Войти» in the header opens the sign-in window (#341, ADR-0032).
const { href: signInHref, open: openSignIn } = useSignInLink()
// The floating «Написать» of a phone opens the quick post (E05-29, ADR-0055); its «Развернуть» leads on to /write.
const { sheetOpen } = useQuickPost()
// «Нет подключения» above the content while the browser is offline (E02-07, ADR-0057).
const online = useOnline()
// The menu's topics: the person's subscribed ones or the popular ones (E11-02, ADR-0088).
const { topics } = useTopicMenu()

// The unread counter of the bell and of the phone's «Уведомления» tab; the bell's panel lists the notifications and
// marks the shown ones read (E12-02, ADR-0093).
const { unread, set: setUnread, refresh: refreshUnread } = useUnreadNotifications()
// Live (E12-04, ADR-0123): a change of the notifications in the account's topic asks for the number again; a rise is
// said politely to a screen reader (docs/ui/notifications.md), a fall (read in another tab) is not.
const arrived = ref('')
useNotificationChanges(async () => {
  const before = unread.value
  await refreshUnread()
  arrived.value = unread.value > before ? t('notifications.arrived', { count: unread.value }) : ''
})
// The counter of «Сообщения» in the left menu and on the phone's tab (E13-02, ADR-0202), live (E13-03, ADR-0203).
const { unread: unreadMessages } = useUnreadMessages()
useMessageChanges()
const counts = computed(() => ({ notifications: unread.value, messages: unreadMessages.value }))
// The bans of the account (E15-05, ADR-0171): the bar «Аккаунт ограничен до …» and the closed «Написать».
const { restrictions } = useAccountRestrictions()
const notifications = notificationsApi()
// The header's search (E14-02, ADR-0097): suggestions through /bff/search-suggestions, the history of this account.
const search = searchApi()
const account = useAccount()
// Enter with no suggestion picked opens the results in the section «Рейтинг» (E14-03, ADR-0124).
async function openResults(query: string, close: () => void) {
  close()
  await navigateTo(searchResultsPath(query))
}
// The right column's «Популярные комментарии» (E08-12, ADR-0105): read only while the column is on the screen.
const asideShown = useMediaQuery(asideQuery)
const popular = usePopularComments(asideShown)
// Its «Интересные блоги» (E14-07, ADR-0233), the same way.
const interesting = useInterestingBlogs(asideShown)
// The post page puts its table of contents (E07-15, ADR-0154) at the top of the right column while it is shown.
const postToc = shallowRef<PostTocSlot | null>(null)
provide(postTocKey, postToc)
// The account menu's "Выйти" (E03-03); its other items lead to pages of their own.
function onAccount(id: string) {
  if (id === 'logout') signOut()
}
</script>

<script lang="ts">
// The right column (hidden on a phone) comes alive after the page (#689, ADR-0264).
const ShellAside = deferHydration(ShellAsidePart)
</script>

<template>
  <ShellLayout
    :current-path="route.path"
    :user="user"
    :topics="topics"
    :write-button="route.meta.writeButton !== false"
    :fullscreen="route.meta.fullscreen === true"
    quick-post
    :offline="!online"
    :restrictions="restrictions"
    :counts="counts"
    :sign-in-href="signInHref"
    @account="onAccount"
    @sign-in="openSignIn"
    @write="sheetOpen = true"
  >
    <!-- The page hydrates in a task of its own, after the shell, and the mounted hooks of all of them run in one more
      (#689, ADR-0264). -->
    <HydrationBreak><slot /></HydrationBreak>
    <HydrationBreak />
    <span class="visually-hidden" aria-live="polite" data-testid="notifications-arrived">{{ arrived }}</span>
    <template #search="{ close }">
      <ShellSearch
        :api="search"
        :history-key="account.historyKey ?? null"
        @close="close()"
        @search="(q: string) => openResults(q, close)"
      />
    </template>
    <template #notifications="{ close }">
      <NotificationList :api="notifications" compact @unread="setUnread" @open="close()" />
    </template>
    <!-- The settings put their sections in the right column instead of the widgets (E04-08). -->
    <template v-if="route.meta.settingsNav" #aside>
      <SettingsNav :current-path="route.path" />
    </template>
    <template v-else #aside>
      <div v-if="asideShown && postToc" class="layout-toc">
        <PostToc :entries="postToc.entries" :active="postToc.active" heading @go="goToHeading" />
      </div>
      <ShellAside
        :comments-state="popular.state.value"
        :blogs-state="interesting.state.value"
        @retry="(widget) => (widget === 'comments' ? popular : interesting).refresh()"
      >
        <template #comments>
          <PopularCommentList :comments="popular.comments.value" :authors="popular.authors.value" />
        </template>
        <template #blogs>
          <InterestingBlogList :blogs="interesting.blogs.value" :subscriptions="interesting.subscriptions" />
        </template>
      </ShellAside>
    </template>
  </ShellLayout>
</template>

<style scoped>
/* The table of contents over the widgets, drawn as one of them (E07-15, ADR-0154). */
.layout-toc {
  margin-bottom: var(--space-4);
  padding: var(--space-5);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
}
</style>

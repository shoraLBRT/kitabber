<script setup lang="ts">
// Desktop shell (E02-05, docs/spec.md section 5, docs/ui/README.md): skip link, header, left menu --size-menu,
// central column --size-feed and the sticky right column --size-aside. Layouts by the breakpoint tokens:
//   from 1240 px  three columns;
//   925–1239 px   left menu and the central column, the right column is hidden;
//   640–924 px    one column with margins, the left menu is hidden;
//   up to 639 px  one column across the full width.
// Below 925 px navigation moves to the phone shell (E02-06): the bottom bar ShellTabBar (and below 640 px the floating
// "Написать" ShellWriteButton) in the "mobile" slot; the left column becomes the "Меню" screen (/menu).
// The header's search button opens the `search` slot (ShellSearch, E14-02), which gives the focus back when it closes.
// In the phone shell the header hides while the page is scrolled down and comes back when it is scrolled up (E08-14,
// useHideOnScroll, ADR-0111); `--shell-header-offset` is how much of the screen it covers, so what sticks under it (the
// «Показать новые» banner, «К следующему новому», «N новых»; each has the class `shell-sticky`) follows it up. A header holding the keyboard's focus stays.
// On a feed the phone's header has a second row, the tabs of the feeds (E08-04b, ShellFeedTabs, ADR-0224): a part of the
// header, so it sticks, hides and comes back with it, and `--shell-header-offset` counts it.
// `fullscreen` (E13-10, ADR-0205) gives a page the whole screen of a phone: below 925 px the header, the bottom bar and
// the floating «Написать» leave, and the page brings its own «назад». From 925 px the shell does not change.
// While the comment form is pinned to the bottom of a phone (E09-16, useBottomForm, ADR-0226), the bottom bar and the
// floating «Написать» leave, and room as tall as the form follows the page: its end can be scrolled out from under it.
// The banner «В приложение» (#591, ShellAppBanner, ADR-0229) lies over the bottom bar on the pages with the floating
// «Написать», which it raises; a page with a panel of its own at the bottom (a post) goes without the banner.
import { computed, nextTick, ref } from 'vue'
import { useBottomFormState } from '../../composables/useBottomForm'
import { headerRevealTop, headerRevealTopWithTabs, useHideOnScroll } from '../../composables/useHideOnScroll'
import { currentFeed, loginPath, type NavItem } from '../../utils/navigation'
import ShellAppBanner from './ShellAppBanner.vue'
import ShellAside from './ShellAside.vue'
import ShellFeedTabs from './ShellFeedTabs.vue'
import ShellHeader, { type ShellUser } from './ShellHeader.vue'
import ShellOfflineBanner from './ShellOfflineBanner.vue'
import ShellWriteButton from './ShellWriteButton.vue'
import ShellRestrictionBanner from './ShellRestrictionBanner.vue'
import type { AccountRestriction } from '../../api/restrictions'
import { t } from '../../i18n'
import ShellNavPart from './ShellNav.vue'
import ShellTabBarPart from './ShellTabBar.vue'
import { deferHydration } from '../../utils/deferred-hydration'

const props = withDefaults(
  defineProps<{
    currentPath: string
    user?: ShellUser | null
    topics?: NavItem[]
    /** Unread counters of the bottom bar by tab id; `notifications` is also the counter on the header's bell. */
    counts?: Partial<Record<string, number>>
    /** `false` hides the floating «Написать» and «В приложение», as the post page does for its action panel (E07-04). */
    writeButton?: boolean
    /** The floating «Написать» opens the quick post (`write`) instead of the full editor (E05-29, ADR-0055). */
    quickPost?: boolean
    /** The browser is offline: «Нет подключения» above the content (E02-07, ADR-0057). */
    offline?: boolean
    /** The bans that hold on the account (E15-05, ADR-0171): the bar above the content; a general one closes «Написать». */
    restrictions?: readonly AccountRestriction[]
    /** The page takes the whole screen of a phone, without the header and the bottom bar (E13-10, ADR-0205). */
    fullscreen?: boolean
    /** The address of a guest's «Войти» in the header (#341). */
    signInHref?: string
  }>(),
  {
    user: null,
    topics: () => [],
    counts: () => ({}),
    writeButton: true,
    quickPost: false,
    offline: false,
    restrictions: () => [],
    fullscreen: false,
    signInHref: loginPath,
  },
)
const emit = defineEmits<{
  search: []
  account: [id: string]
  write: []
  'sign-in': [event: MouseEvent]
}>()

const writeLocked = computed(() =>
  props.restrictions.some((r) => r.kind === 'general') ? t('restrictions.writeLocked') : null,
)

const searchOpen = ref(false)
const appBannerRoom = ref(0)
const bottomForm = useBottomFormState()
const feedTabs = computed(() => currentFeed(props.currentPath) !== undefined)
const header = useHideOnScroll(() => (feedTabs.value ? headerRevealTopWithTabs : headerRevealTop))
const root = ref<HTMLElement | null>(null)

function openSearch() {
  searchOpen.value = true
  emit('search')
}

function closeSearch() {
  searchOpen.value = false
  void nextTick(() => root.value?.querySelector<HTMLElement>('.shell-header__search')?.focus())
}
</script>

<script lang="ts">
// The left menu (hidden on a phone) and the bottom bar (hidden on a desktop) come alive after the page (#689, ADR-0264).
const ShellNav = deferHydration(ShellNavPart)
const ShellTabBar = deferHydration(ShellTabBarPart)
</script>

<template>
  <div
    ref="root"
    class="shell"
    :class="{
      'shell--header-hidden': header.hidden.value,
      'shell--fullscreen': fullscreen,
      'shell--feed-tabs': feedTabs,
    }"
    data-testid="shell"
  >
    <a href="#content" class="shell__skip">{{ t('shell.skipToContent') }}</a>
    <ShellHeader
      class="shell__header"
      :user="user"
      :unread="counts.notifications ?? 0"
      :write-locked="writeLocked"
      :sign-in-href="signInHref"
      @search="openSearch()"
      @account="emit('account', $event)"
      @sign-in="emit('sign-in', $event)"
    >
      <template v-if="$slots.notifications" #notifications="{ close }">
        <slot name="notifications" :close="close" />
      </template>
      <template v-if="feedTabs" #tabs><ShellFeedTabs :current-path="currentPath" /></template>
    </ShellHeader>
    <div class="shell__body">
      <div class="shell__menu" data-column="menu">
        <ShellNav :current-path="currentPath" :topics="topics" :counts="counts" />
      </div>
      <main id="content" class="shell__content" tabindex="-1" data-column="feed">
        <ShellOfflineBanner v-if="offline" />
        <ShellRestrictionBanner v-if="restrictions.length > 0" :restrictions="restrictions" />
        <slot />
      </main>
      <div class="shell__aside" data-column="aside">
        <slot name="aside"><ShellAside /></slot>
      </div>
    </div>
    <slot v-if="searchOpen" name="search" :close="closeSearch" />
    <div
      v-if="bottomForm.pinned.value !== null"
      :style="{ height: `${bottomForm.room.value}px` }"
      aria-hidden="true"
      data-testid="bottom-form-room"
    />
    <slot v-else-if="!fullscreen" name="mobile">
      <ShellWriteButton
        v-if="writeButton"
        :quick="quickPost"
        :locked="writeLocked"
        :raised="appBannerRoom"
        @write="emit('write')"
      />
      <ShellAppBanner v-if="writeButton" @room="appBannerRoom = $event" />
      <ShellTabBar :current-path="currentPath" :counts="counts" />
    </slot>
  </div>
</template>

<style scoped>
.shell {
  --shell-header-offset: calc(var(--space-16) + env(safe-area-inset-top));

  min-height: 100vh;
}

.shell__header {
  transition: transform 0.2s ease;
}

.shell__skip {
  position: absolute;
  top: var(--space-2);
  left: var(--space-2);
  z-index: 20;
  padding: var(--space-2) var(--space-4);
  border-radius: var(--radius-md);
  background: var(--color-accent);
  color: var(--color-on-accent);
  transform: translateY(-200%);
}

.shell__skip:focus {
  transform: none;
}

.shell__body {
  display: grid;
  grid-template-columns: var(--size-menu) var(--size-feed) var(--size-aside);
  justify-content: center;
  align-items: start;
  column-gap: var(--space-6);
  padding: var(--space-6) var(--space-6) var(--space-16);
}

.shell__menu,
.shell__aside {
  position: sticky;
  top: calc(var(--space-16) + var(--space-6));
  max-height: calc(100vh - var(--space-16) - var(--space-6) * 2);
  overflow-y: auto;
}

.shell__content {
  min-width: 0;
}

.shell__content:focus {
  outline: none;
}

@media (max-width: 1239px) {
  .shell__body {
    grid-template-columns: var(--size-menu) minmax(0, var(--size-feed));
  }

  .shell__aside {
    display: none;
  }
}

@media (max-width: 924px) {
  .shell__body {
    grid-template-columns: minmax(0, var(--size-feed));
    /* Room for the fixed bottom bar: its height, the floating button and the safe area. */
    padding: var(--space-4) var(--space-4)
      calc(
        var(--size-tab-bar) + 2 * var(--space-1) + var(--size-border) + var(--space-16) +
          env(safe-area-inset-bottom)
      );
  }

  .shell__menu {
    display: none;
  }

  /* The tabs of the feeds are the header's second row. */
  .shell--feed-tabs {
    --shell-header-offset: calc(var(--space-16) + var(--size-touch) + env(safe-area-inset-top));
  }

  .shell--feed-tabs .shell__header {
    height: var(--shell-header-offset);
  }

  /*
   * The phone header hides above the top edge; sticky things then keep clear of the notch's safe area only. The
   * offset changes on them alone (class `shell-sticky`), not on the shell: a variable changed on the shell is inherited
   * by the whole page, and every hide would restyle a tree of 1000 comments.
   */
  .shell--header-hidden:not(:has(.shell__header :focus-visible)) :deep(.shell-sticky) {
    --shell-header-offset: env(safe-area-inset-top);
  }

  .shell--header-hidden:not(:has(.shell__header :focus-visible)) .shell__header {
    transform: translateY(-100%);
  }

  /*
   * A full-screen page of a phone (E13-10, ADR-0205): no header, no bottom bar; the page keeps clear of the notch and
   * of the home indicator only.
   */
  .shell--fullscreen {
    --shell-header-offset: env(safe-area-inset-top);
  }

  .shell--fullscreen .shell__header {
    display: none;
  }

  .shell.shell--fullscreen .shell__body {
    padding: env(safe-area-inset-top) 0 env(safe-area-inset-bottom);
  }
}

@media (prefers-reduced-motion: reduce) {
  .shell__header {
    transition: none;
  }
}

@media (max-width: 639px) {
  .shell__body {
    grid-template-columns: minmax(0, 1fr);
    padding: var(--space-4) 0
      calc(
        var(--size-tab-bar) + 2 * var(--space-1) + var(--size-border) + var(--space-16) +
          env(safe-area-inset-bottom)
      );
  }
}
</style>

<script setup lang="ts">
// The feeds under the header of the phone shell (E08-04b #413, docs/ui/feed.md, docs/spec.md section 5 «Мобильная
// версия», ADR-0224): «Популярное», «Свежее», «Моя лента». Below 925 px the left menu is hidden, and this strip is the
// way between the feeds. Each feed has an address of its own, so these are links of a navigation landmark with
// `aria-current`, not an ARIA tablist (ui/UiTabs.vue switches panels). The strip is the header's second row: it hides
// and comes back with it (ADR-0111). What does not fit scrolls sideways, and the current feed is brought into view.
// A tap on the feed already open scrolls the page to the top, as in the bottom bar (ShellTabBar).
import { nextTick, onMounted, ref, watch } from 'vue'
import { currentFeed, feedNav, isOwnScreen, type NavItem } from '../../utils/navigation'
import { t } from '../../i18n'

const props = defineProps<{
  /** Path of the current route. */
  currentPath: string
}>()

const list = ref<HTMLElement | null>(null)

/** Scrolls the strip alone: `scrollIntoView` could move the page too. */
function showCurrent() {
  const strip = list.value
  const link = strip?.querySelector<HTMLElement>('[aria-current]')
  if (!strip || !link) return
  const outer = strip.getBoundingClientRect()
  const inner = link.getBoundingClientRect()
  if (inner.left < outer.left) strip.scrollLeft += inner.left - outer.left
  else if (inner.right > outer.right) strip.scrollLeft += inner.right - outer.right
}

onMounted(showCurrent)
watch(
  () => props.currentPath,
  () => nextTick(showCurrent),
)

function onClick(item: NavItem, event: MouseEvent) {
  // From the top of a period «Популярное» still leads to the feed by hotness; a click for a new tab stays a link.
  if (!isOwnScreen(item, props.currentPath)) return
  if (event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return
  event.preventDefault()
  const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false
  window.scrollTo({ top: 0, behavior: reduced ? 'auto' : 'smooth' })
}
</script>

<template>
  <nav class="feed-tabs" :aria-label="t('shell.feedTabs')" data-testid="feed-tabs">
    <ul ref="list" class="feed-tabs__list">
      <li v-for="item in feedNav" :key="item.id" class="feed-tabs__item">
        <NuxtLink
          :to="item.to"
          class="feed-tabs__link"
          :aria-current="item.id === currentFeed(currentPath)?.id ? 'page' : undefined"
          :data-feed="item.id"
          @click="onClick(item, $event)"
          >{{ item.label }}</NuxtLink
        >
      </li>
    </ul>
  </nav>
</template>

<style scoped>
.feed-tabs {
  display: none;
  flex: none;
}

.feed-tabs__list {
  display: flex;
  gap: var(--space-1);
  margin: 0;
  /* With the links' own padding the first label starts under the logo. */
  padding: 0 calc(var(--space-3) + env(safe-area-inset-right)) 0
    calc(var(--space-3) + env(safe-area-inset-left));
  overflow-x: auto;
  overscroll-behavior-x: contain;
  list-style: none;
  scrollbar-width: none;
}

.feed-tabs__item {
  flex: none;
}

.feed-tabs__link {
  display: flex;
  align-items: center;
  height: var(--size-touch);
  box-sizing: border-box;
  padding: 0 var(--space-3);
  border-bottom: var(--size-focus-ring) solid transparent;
  color: var(--color-muted);
  font-weight: var(--font-weight-medium);
  text-decoration: none;
  white-space: nowrap;
}

.feed-tabs__link:hover {
  color: var(--color-text);
}

.feed-tabs__link[aria-current='page'] {
  border-bottom-color: var(--color-accent);
  color: var(--color-text);
}

.feed-tabs__link:focus-visible {
  outline-offset: calc(-1 * var(--size-focus-ring));
}

@media (max-width: 924px) {
  .feed-tabs {
    display: block;
  }
}

@media (max-width: 639px) {
  .feed-tabs__list {
    padding: 0 calc(var(--space-1) + env(safe-area-inset-right)) 0
      calc(var(--space-1) + env(safe-area-inset-left));
  }
}
</style>

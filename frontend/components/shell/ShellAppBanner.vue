<script setup lang="ts">
// The banner «В приложение» (#591, docs/spec.md section 5, ADR-0229): on a phone, above the bottom bar, it offers to put
// the site on the home screen. Where the browser can install (Chromium on Android) a button opens its dialog; on iOS the
// banner says what to press; elsewhere there is none (useAppBanner). Like the cookie banner it takes no focus, renders
// in the browser only and lies over the page, so nothing moves when it comes; room as tall as the banner follows the page.
// `room` tells the shell how far to raise the floating «Написать», which would be under it.
import { onBeforeUnmount, ref, watch } from 'vue'
import { Download, Share, X } from 'lucide-vue-next'
import brand from '../../../brand/brand.json'
import { useAppBanner } from '../../composables/useAppBanner'
import UiButton from '../ui/UiButton.vue'
import { t } from '../../i18n'

const emit = defineEmits<{ room: [height: number] }>()
const { way, prompting, install, close } = useAppBanner()

const banner = ref<HTMLElement | null>(null)
const height = ref(0)
let observer: ResizeObserver | undefined
watch(banner, (element) => {
  observer?.disconnect()
  height.value = element?.offsetHeight ?? 0
  if (!element || typeof ResizeObserver === 'undefined') return
  observer = new ResizeObserver(() => {
    height.value = element.offsetHeight
  })
  observer.observe(element)
})
watch(height, (value) => emit('room', value))
onBeforeUnmount(() => {
  observer?.disconnect()
  emit('room', 0)
})

// The pressed button goes with the banner: the focus goes to the content, and the page stays where it was.
watch(
  way,
  (now) => {
    if (now === null && banner.value?.contains(document.activeElement))
      document.getElementById('content')?.focus({ preventScroll: true })
  },
  { flush: 'pre' },
)
</script>

<template>
  <section
    v-if="way"
    ref="banner"
    class="app-banner"
    :aria-label="t('appBanner.title')"
    data-testid="app-banner"
  >
    <component :is="way === 'prompt' ? Download : Share" class="app-banner__icon" aria-hidden="true" />
    <div class="app-banner__body">
      <p class="app-banner__title">{{ t('appBanner.title') }}</p>
      <p class="app-banner__text">
        {{ t(way === 'prompt' ? 'appBanner.prompt' : 'appBanner.byHand', { brand: brand.name }) }}
      </p>
      <UiButton v-if="way === 'prompt'" class="app-banner__install" :busy="prompting" @click="install">
        {{ t('appBanner.install') }}
      </UiButton>
    </div>
    <button type="button" class="app-banner__close" :aria-label="t('appBanner.close')" @click="close">
      <X class="app-banner__close-icon" aria-hidden="true" />
    </button>
  </section>
  <div v-if="way" class="app-banner__space" :style="{ height: `${height}px` }" aria-hidden="true" />
</template>

<style scoped>
/* Above the bottom bar of the phone shell (ShellTabBar.vue), under windows and the cookie banner. */
.app-banner {
  position: fixed;
  right: calc(var(--space-2) + env(safe-area-inset-right));
  bottom: calc(
    var(--size-tab-bar) + 2 * var(--space-1) + var(--size-border) + var(--space-2) +
      env(safe-area-inset-bottom)
  );
  z-index: 11;
  display: flex;
  align-items: flex-start;
  gap: var(--space-3);
  box-sizing: border-box;
  max-width: var(--size-aside);
  padding: var(--space-3) var(--space-1) var(--space-3) var(--space-4);
  border: var(--size-border) solid var(--color-border);
  border-radius: var(--radius-lg);
  background: var(--color-surface);
  box-shadow: 0 var(--space-1) var(--space-4) var(--color-shadow);
  color: var(--color-text);
}

.app-banner__icon {
  flex-shrink: 0;
  width: var(--size-icon-md);
  height: var(--size-icon-md);
  color: var(--color-accent);
}

.app-banner__body {
  flex: 1 1 auto;
  min-width: 0;
}

.app-banner__title,
.app-banner__text {
  margin: 0;
  font-size: var(--font-size-sm);
  line-height: var(--line-height-normal);
}

.app-banner__title {
  font-weight: var(--font-weight-medium);
}

.app-banner__install {
  min-height: var(--size-touch);
  margin-top: var(--space-2);
}

.app-banner__close {
  display: inline-flex;
  flex-shrink: 0;
  align-items: center;
  justify-content: center;
  width: var(--size-touch);
  height: var(--size-touch);
  margin-top: calc(-1 * var(--space-2));
  padding: 0;
  border: 0;
  border-radius: var(--radius-md);
  background: transparent;
  color: var(--color-muted);
  cursor: pointer;
}

.app-banner__close-icon {
  width: var(--space-5);
  height: var(--space-5);
}

@media (max-width: 639px) {
  .app-banner {
    left: calc(var(--space-2) + env(safe-area-inset-left));
    max-width: none;
  }
}
</style>

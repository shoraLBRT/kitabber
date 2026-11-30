<script setup lang="ts">
// Image (E06-04, ADR-0040): the one way the site shows a picture. The element takes the picture's proportions from
// width and height before a byte arrives, so the layout does not jump; the browser picks from the sources (a srcset
// of signed imgproxy links, ADR-0037) the one that fits the box at the screen's density, and fetches a picture off
// the screen only when it comes near. Pass eager for the picture a page opens with. States (data-state): empty (no
// link), loading, loaded, error; empty and error keep the box and show a placeholder in place of the picture.
// With a preview (E06-03, ADR-0067) the box is filled, until the picture paints, with its dominant colour and its tiny
// version stretched and blurred by an SVG filter: drawn on the server, it shows before scripts and before any request.
// With a loop (an animated GIF, E06-08, ADR-0164) the box is a muted looping video instead, its poster the picture's
// first frame; it plays only while on the screen and only when autoplay is allowed (the setting «Проигрывать видео в
// лентах сразу, без звука» and no `prefers-reduced-motion: reduce`, composables/useVideoAutoplay.ts), otherwise it
// stays on the poster. A browser that plays neither file keeps the poster too.
import { ImageIcon, ImageOff } from 'lucide-vue-next'
import { computed, getCurrentInstance, onBeforeUnmount, onMounted, ref, watch } from 'vue'
import type { ImageLoop, ImagePreview, ImageSource } from '../../types/ui'
import { autoplayAllowed } from '../../composables/useVideoAutoplay'
import { t } from '../../i18n'

const props = withDefaults(
  defineProps<{
    /** The picture's link; without it the widest of the sources. */
    src?: string | null
    /** The same picture in several widths, for the srcset. */
    sources?: readonly ImageSource[]
    /** How wide the picture is shown, the sizes attribute: the browser picks a source from it. */
    sizes?: string
    /** The picture's proportions, in pixels: the box is reserved from them. */
    width: number
    height: number
    alt: string
    /** Load at once and ahead of other pictures: the first screen of a page. */
    eager?: boolean
    fit?: 'cover' | 'contain'
    /** The blurred stand-in shown until the picture arrives. */
    preview?: ImagePreview | null
    /** The looping video of an animated GIF (ADR-0164): played muted in place of the picture, which is its poster. */
    loop?: ImageLoop | null
  }>(),
  { src: undefined, sources: () => [], sizes: '100vw', fit: 'cover', preview: null, loop: null },
)

const emit = defineEmits<{ load: []; error: [] }>()

const status = ref<'loading' | 'loaded' | 'error'>('loading')
const img = ref<HTMLImageElement>()

const sorted = computed(() => [...props.sources].sort((a, b) => a.width - b.width))
const link = computed(() => props.src || sorted.value.at(-1)?.url)
const srcset = computed(() =>
  sorted.value.length > 0
    ? sorted.value.map((source) => `${source.url} ${source.width}w`).join(', ')
    : undefined,
)
const state = computed(() => (link.value ? status.value : 'empty'))
const ratio = computed(() => `${props.width} / ${props.height}`)

// Only what the server makes: a colour #rrggbb and a base64 picture; anything else is not put into the style.
const previewColor = computed(() =>
  props.preview && /^#[0-9a-f]{6}$/i.test(props.preview.color) ? props.preview.color : undefined,
)

// The tiny picture stretched over the box's proportions and blurred by about one of its own pixels (16 on the longer
// side); the alpha table keeps the blurred edges opaque.
const blurred = computed(() => {
  const image = props.preview?.image
  if (!image || !/^data:image\/(webp|png|jpeg);base64,[A-Za-z0-9+/=]+$/.test(image)) return undefined
  const deviation = Math.max(props.width, props.height) / 16
  const svg =
    `<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 ${props.width} ${props.height}'>` +
    `<filter id='b' color-interpolation-filters='sRGB'><feGaussianBlur stdDeviation='${deviation}'/>` +
    `<feComponentTransfer><feFuncA type='discrete' tableValues='1 1'/></feComponentTransfer></filter>` +
    `<image width='100%' height='100%' preserveAspectRatio='none' filter='url(#b)' href='${image}'/></svg>`
  return `url("data:image/svg+xml,${encodeURIComponent(svg)}")`
})

// The stand-in shows only while the picture loads: a transparent picture does not show it through once painted.
const previewing = computed(() => state.value === 'loading' && !!(previewColor.value || blurred.value))
const style = computed(() => ({
  aspectRatio: ratio.value,
  backgroundColor: previewing.value ? previewColor.value : undefined,
  backgroundImage: previewing.value ? blurred.value : undefined,
}))

function loaded() {
  status.value = 'loaded'
  emit('load')
}

function failed() {
  status.value = 'error'
  emit('error')
}

// A picture rendered on the server may load or fail before hydration, when @load and @error are not listened to yet.
// Hydration hands the component its element from the server's HTML before setup; a picture created on the client
// reports to the listeners. A lazy picture the browser has not fetched yet has no current source: still loading.
const hydrating = !!getCurrentInstance()?.vnode.el
onMounted(() => {
  const element = img.value
  if (!hydrating || !element?.complete || element.currentSrc === '') return
  // A tiny picture taken for a dense screen can have a natural width under one pixel, reported as 0: only decoding
  // tells it from a broken one.
  if (element.naturalWidth > 0) loaded()
  else element.decode().then(loaded, failed)
})

watch([link, srcset], () => {
  status.value = 'loading'
})

// The loop's poster: the narrowest source at least 640 pixels wide, as a poster takes one link and no srcset.
const poster = computed(() => sorted.value.find((source) => source.width >= 640)?.url ?? link.value)
const video = ref<HTMLVideoElement>()
const mounted = ref(false)
const visible = ref(false)
const playing = computed(() => mounted.value && visible.value && autoplayAllowed())
let observer: IntersectionObserver | null = null

onMounted(() => {
  mounted.value = true
  const element = video.value
  if (!element) return
  // Muted as a property too: a browser lets only a muted video start by itself.
  element.muted = true
  if (typeof IntersectionObserver !== 'function') {
    visible.value = true
    return
  }
  observer = new IntersectionObserver((records) => {
    visible.value = records.some((record) => record.isIntersecting)
  })
  observer.observe(element)
})

onBeforeUnmount(() => observer?.disconnect())

watch(playing, (on) => {
  const element = video.value
  if (!element) return
  if (!on) {
    element.pause()
    return
  }
  // A browser may still refuse, or play neither file: the poster stays, as the picture would.
  void Promise.resolve()
    .then(() => element.play())
    .catch(() => undefined)
})
</script>

<template>
  <video
    v-if="loop && link"
    ref="video"
    class="ui-image"
    :class="`ui-image--${fit}`"
    data-testid="ui-image-loop"
    :data-playing="String(playing)"
    :style="{ aspectRatio: ratio, backgroundColor: previewColor }"
    :poster="poster"
    :width="width"
    :height="height"
    :autoplay="playing"
    muted
    loop
    playsinline
    disablepictureinpicture
    preload="none"
    role="img"
    :aria-label="alt || undefined"
  >
    <source v-if="loop.webm" :src="loop.webm" type="video/webm" />
    <source :src="loop.mp4" type="video/mp4" />
  </video>
  <img
    v-else-if="state === 'loading' || state === 'loaded'"
    ref="img"
    class="ui-image"
    :class="`ui-image--${fit}`"
    :data-state="state"
    :data-preview="previewing ? '' : undefined"
    :style="style"
    :src="link"
    :srcset="srcset"
    :sizes="srcset ? sizes : undefined"
    :width="width"
    :height="height"
    :alt="alt"
    :loading="eager ? 'eager' : 'lazy'"
    :fetchpriority="eager ? 'high' : undefined"
    decoding="async"
    @load="loaded"
    @error="failed"
  />
  <span
    v-else
    class="ui-image ui-image--placeholder"
    :data-state="state"
    :style="{ aspectRatio: ratio }"
    :role="alt ? 'img' : undefined"
    :aria-label="alt || undefined"
  >
    <ImageOff v-if="state === 'error'" class="ui-image__icon" aria-hidden="true" />
    <ImageIcon v-else class="ui-image__icon" aria-hidden="true" />
    <span v-if="state === 'error'" class="ui-image__caption" aria-hidden="true">{{
      t('common.loadFailed')
    }}</span>
  </span>
</template>

<style scoped>
/* Defaults at the lowest specificity, so a class from the parent (a size, a shape) overrides them. */
:where(.ui-image) {
  display: block;
  width: 100%;
  height: auto;
}

/* The box keeps the picture's proportions in every state; the subtle surface shows until the picture paints. */
.ui-image {
  max-width: 100%;

  background: var(--color-surface-subtle);
}

/* The stand-in of a preview fills the box, which already has the picture's proportions. */
.ui-image[data-preview] {
  background-repeat: no-repeat;
  background-position: center;
  background-size: 100% 100%;
}

.ui-image--cover {
  object-fit: cover;
}

.ui-image--contain {
  object-fit: contain;
}

.ui-image--placeholder {
  display: flex;
  flex-direction: column;
  gap: var(--space-1);
  align-items: center;
  justify-content: center;
  overflow: hidden;
  color: var(--color-muted);
  font-size: var(--font-size-xs);
  text-align: center;
}

.ui-image__icon {
  width: var(--space-6);
  max-width: 50%;
  height: var(--space-6);
  max-height: 50%;
}

.ui-image__caption {
  max-width: 100%;
  padding-inline: var(--space-2);
  overflow: hidden;
  white-space: nowrap;
  text-overflow: ellipsis;
}
</style>

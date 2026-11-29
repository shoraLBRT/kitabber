<script setup lang="ts">
// The full-screen image viewer (E06-05, FR-MEDIA, ADR-0134): a picture of a post opened over the page, the pictures of
// its gallery paged by the arrows, the buttons and a sideways swipe; a single photo has no paging. The scale changes
// with the wheel, a pinch and + / −, keeping the point under the cursor or the fingers in place; a zoomed picture is
// moved by a drag. Esc, the close button and a swipe down close it. Nothing goes into the address: the viewer is a
// state of the page. It is a modal dialog (ADR-0013): focus moves to the close button and stays inside, and returns
// to the picture that opened it. The picture is drawn by UiImage from the post's sources at the screen's width, so the
// browser takes the largest it needs. The maths of fit, zoom, pan and swipe is in utils/image-viewer.ts.
import { ChevronLeft, ChevronRight, Minus, Plus, X } from 'lucide-vue-next'
import { computed, nextTick, onBeforeUnmount, ref, watch } from 'vue'
import UiImage from '../ui/UiImage.vue'
import type { ViewerPicture } from '../../types/ui'
import { trapTab } from '../../utils/focus'
import {
  clampPan,
  distance,
  fitSize,
  midpoint,
  pageTo,
  pinchZoom,
  restingView,
  swipeOf,
  wheelZoom,
  zoomAt,
  zoomStep,
  type Point,
  type ViewerSize,
  type ViewState,
} from '../../utils/image-viewer'
import { t } from '../../i18n'

const props = withDefaults(defineProps<{ pictures: readonly ViewerPicture[]; caption?: string }>(), {
  caption: '',
})

const open = defineModel<boolean>('open', { default: false })
const index = defineModel<number>('index', { default: 0 })

const dialog = ref<HTMLElement>()
const stage = ref<HTMLElement>()
const closeButton = ref<HTMLButtonElement>()

const count = computed(() => props.pictures.length)
const current = computed(() => props.pictures[Math.min(index.value, count.value - 1)])
const paged = computed(() => count.value > 1)

const stageSize = ref<ViewerSize>({ width: 0, height: 0 })
const fitted = computed(() =>
  current.value
    ? fitSize({ width: current.value.width, height: current.value.height }, stageSize.value)
    : { width: 0, height: 0 },
)
const view = ref<ViewState>({ ...restingView })
/** The finger's sideways or downward pull of a picture at rest, before it is let go. */
const pull = ref<Point>({ x: 0, y: 0 })
const dragging = ref(false)
const zoomed = computed(() => view.value.scale > 1.001)

const frameStyle = computed(() => ({
  width: `${fitted.value.width}px`,
  height: `${fitted.value.height}px`,
  transform: `translate(${view.value.x + pull.value.x}px, ${view.value.y + pull.value.y}px) scale(${view.value.scale})`,
  opacity: pull.value.y > 0 ? String(Math.max(0.4, 1 - pull.value.y / 400)) : undefined,
}))

function measure() {
  const rect = stage.value?.getBoundingClientRect()
  if (rect) stageSize.value = { width: rect.width, height: rect.height }
  view.value = clampPan(view.value, fitted.value, stageSize.value)
}

function reset() {
  view.value = { ...restingView }
  pull.value = { x: 0, y: 0 }
}

function close() {
  open.value = false
}

function page(step: number) {
  const next = pageTo(index.value, step, count.value)
  if (next === index.value) return
  index.value = next
  reset()
}

/** A point of the screen relative to the centre of the stage. */
function fromCentre(clientX: number, clientY: number): Point {
  const rect = stage.value?.getBoundingClientRect()
  if (!rect) return { x: 0, y: 0 }
  return { x: clientX - rect.left - rect.width / 2, y: clientY - rect.top - rect.height / 2 }
}

function zoomBy(factor: number) {
  view.value = zoomAt(view.value, view.value.scale * factor, { x: 0, y: 0 }, fitted.value, stageSize.value)
}

function onKeydown(event: KeyboardEvent) {
  switch (event.key) {
    case 'Escape':
      event.preventDefault()
      event.stopPropagation()
      close()
      return
    case 'ArrowLeft':
      event.preventDefault()
      page(-1)
      return
    case 'ArrowRight':
      event.preventDefault()
      page(1)
      return
    case '+':
    case '=':
      event.preventDefault()
      zoomBy(zoomStep)
      return
    case '-':
      event.preventDefault()
      zoomBy(1 / zoomStep)
      return
    case '0':
      event.preventDefault()
      reset()
      return
    default:
      if (dialog.value) trapTab(event, dialog.value)
  }
}

function onWheel(event: WheelEvent) {
  event.preventDefault()
  const at = fromCentre(event.clientX, event.clientY)
  view.value = zoomAt(
    view.value,
    wheelZoom(view.value.scale, event.deltaY, event.deltaMode),
    at,
    fitted.value,
    stageSize.value,
  )
}

// Pointers on the stage: one moves a zoomed picture or pulls a resting one (a swipe on release), two pinch.
const pointers = new Map<number, Point>()
let gesture:
  | { kind: 'drag'; start: Point; from: ViewState }
  | { kind: 'pinch'; distance: number; centre: Point; from: ViewState }
  | null = null

function startGesture() {
  const points = [...pointers.values()]
  if (points.length >= 2) {
    const [a, b] = points as [Point, Point]
    gesture = { kind: 'pinch', distance: distance(a, b), centre: midpoint(a, b), from: { ...view.value } }
    pull.value = { x: 0, y: 0 }
  } else if (points.length === 1) {
    gesture = { kind: 'drag', start: points[0]!, from: { ...view.value } }
  } else {
    gesture = null
  }
}

function onPointerDown(event: PointerEvent) {
  if (event.pointerType === 'mouse' && event.button !== 0) return
  if ((event.target as Element | null)?.closest('button')) return
  stage.value?.setPointerCapture?.(event.pointerId)
  pointers.set(event.pointerId, { x: event.clientX, y: event.clientY })
  dragging.value = true
  startGesture()
}

function onPointerMove(event: PointerEvent) {
  if (!pointers.has(event.pointerId) || !gesture) return
  pointers.set(event.pointerId, { x: event.clientX, y: event.clientY })
  if (gesture.kind === 'pinch') {
    const [a, b] = [...pointers.values()] as [Point, Point]
    if (!b) return
    const centre = midpoint(a, b)
    const scale = pinchZoom(gesture.from.scale, gesture.distance, distance(a, b))
    const at = fromCentre(gesture.centre.x, gesture.centre.y)
    const zoomedView = zoomAt(gesture.from, scale, at, fitted.value, stageSize.value)
    view.value = clampPan(
      {
        ...zoomedView,
        x: zoomedView.x + centre.x - gesture.centre.x,
        y: zoomedView.y + centre.y - gesture.centre.y,
      },
      fitted.value,
      stageSize.value,
    )
    return
  }
  const dx = event.clientX - gesture.start.x
  const dy = event.clientY - gesture.start.y
  if (gesture.from.scale > 1.001) {
    view.value = clampPan(
      { ...gesture.from, x: gesture.from.x + dx, y: gesture.from.y + dy },
      fitted.value,
      stageSize.value,
    )
  } else {
    // At rest the picture follows the finger sideways (to page) or down (to close).
    pull.value =
      Math.abs(dx) >= Math.abs(dy) ? { x: paged.value ? dx : 0, y: 0 } : { x: 0, y: Math.max(0, dy) }
  }
}

function onPointerUp(event: PointerEvent) {
  if (!pointers.has(event.pointerId)) return
  const ended = gesture
  const last = pointers.get(event.pointerId)!
  pointers.delete(event.pointerId)
  if (pointers.size > 0) {
    // One finger of a pinch lifted: the other carries on as a drag from here.
    startGesture()
    return
  }
  dragging.value = false
  gesture = null
  if (ended?.kind === 'drag' && ended.from.scale <= 1.001 && event.type === 'pointerup') {
    const swipe = swipeOf(last.x - ended.start.x, last.y - ended.start.y)
    pull.value = { x: 0, y: 0 }
    if (swipe === 'close') close()
    else if (swipe === 'next') page(1)
    else if (swipe === 'previous') page(-1)
    return
  }
  pull.value = { x: 0, y: 0 }
}

let returnTo: HTMLElement | null = null
let bodyOverflow = ''

watch(
  open,
  async (isOpen) => {
    if (typeof document === 'undefined') return
    if (isOpen) {
      returnTo = document.activeElement instanceof HTMLElement ? document.activeElement : null
      bodyOverflow = document.body.style.overflow
      document.body.style.overflow = 'hidden'
      reset()
      window.addEventListener('resize', measure)
      await nextTick()
      measure()
      closeButton.value?.focus()
    } else {
      document.body.style.overflow = bodyOverflow
      window.removeEventListener('resize', measure)
      pointers.clear()
      gesture = null
      dragging.value = false
      if (returnTo?.isConnected) returnTo.focus()
      returnTo = null
    }
  },
  { immediate: true },
)

onBeforeUnmount(() => {
  if (open.value && typeof document !== 'undefined') {
    document.body.style.overflow = bodyOverflow
    window.removeEventListener('resize', measure)
  }
})
</script>

<!-- eslint-disable vue/no-v-html -- the caption is cleaned by cleanInlineHtml (ADR-0023, ADR-0045) -->
<template>
  <Teleport to="#teleports">
    <div
      v-if="open && current"
      ref="dialog"
      class="image-viewer"
      role="dialog"
      aria-modal="true"
      :aria-label="t('viewer.title')"
      data-testid="image-viewer"
      :data-index="index"
      :data-zoomed="zoomed ? '' : undefined"
      tabindex="-1"
      @keydown="onKeydown"
    >
      <div class="image-viewer__bar">
        <span
          v-if="paged"
          class="image-viewer__counter"
          aria-live="polite"
          data-testid="image-viewer-counter"
          >{{ t('viewer.counter', { number: index + 1, count }) }}</span
        >
        <span class="image-viewer__spacer" />
        <button
          type="button"
          class="image-viewer__button"
          :aria-label="t('viewer.zoomOut')"
          :disabled="!zoomed"
          @click="zoomBy(1 / zoomStep)"
        >
          <Minus aria-hidden="true" />
        </button>
        <button
          type="button"
          class="image-viewer__button"
          :aria-label="t('viewer.zoomIn')"
          :disabled="view.scale >= 4"
          @click="zoomBy(zoomStep)"
        >
          <Plus aria-hidden="true" />
        </button>
        <button
          ref="closeButton"
          type="button"
          class="image-viewer__button"
          :aria-label="t('viewer.close')"
          data-testid="image-viewer-close"
          @click="close"
        >
          <X aria-hidden="true" />
        </button>
      </div>

      <div
        ref="stage"
        class="image-viewer__stage"
        data-testid="image-viewer-stage"
        @wheel="onWheel"
        @pointerdown="onPointerDown"
        @pointermove="onPointerMove"
        @pointerup="onPointerUp"
        @pointercancel="onPointerUp"
      >
        <div
          class="image-viewer__frame"
          :class="{ 'image-viewer__frame--moving': dragging }"
          :style="frameStyle"
          data-testid="image-viewer-frame"
          :data-scale="view.scale.toFixed(2)"
        >
          <UiImage
            :key="index"
            class="image-viewer__picture"
            data-testid="image-viewer-picture"
            :sources="current.sources"
            :preview="current.preview"
            sizes="100vw"
            :width="current.width"
            :height="current.height"
            :alt="current.alt"
            fit="contain"
            eager
            draggable="false"
          />
        </div>
        <button
          v-if="paged && index > 0"
          type="button"
          class="image-viewer__button image-viewer__nav image-viewer__nav--previous"
          :aria-label="t('viewer.previous')"
          @click="page(-1)"
        >
          <ChevronLeft aria-hidden="true" />
        </button>
        <button
          v-if="paged && index < count - 1"
          type="button"
          class="image-viewer__button image-viewer__nav image-viewer__nav--next"
          :aria-label="t('viewer.next')"
          @click="page(1)"
        >
          <ChevronRight aria-hidden="true" />
        </button>
      </div>

      <p v-if="caption" class="image-viewer__caption" dir="auto" v-html="caption" />
    </div>
  </Teleport>
</template>

<style scoped>
.image-viewer {
  position: fixed;
  z-index: 60;
  inset: 0;
  display: flex;
  flex-direction: column;
  padding: env(safe-area-inset-top) env(safe-area-inset-right) env(safe-area-inset-bottom)
    env(safe-area-inset-left);
  background: var(--color-background);
  color: var(--color-text);
  animation: image-viewer-in 0.15s ease-out;
}

.image-viewer:focus-visible {
  outline: 0;
}

.image-viewer__bar {
  display: flex;
  align-items: center;
  gap: var(--space-1);
  padding: var(--space-2) var(--space-3);
}

.image-viewer__counter {
  font-size: var(--font-size-sm);
  font-variant-numeric: tabular-nums;
}

.image-viewer__spacer {
  flex: 1;
}

.image-viewer__button {
  display: inline-flex;
  align-items: center;
  justify-content: center;
  width: var(--space-10);
  height: var(--space-10);
  border: 0;
  border-radius: var(--radius-full);
  background: var(--color-surface-subtle);
  color: inherit;
  cursor: pointer;
}

.image-viewer__button:hover:not(:disabled) {
  background: var(--color-border);
}

.image-viewer__button:disabled {
  opacity: 0.4;
  cursor: default;
}

.image-viewer__button:focus-visible {
  outline: var(--size-focus-ring) solid var(--color-focus);
  outline-offset: var(--size-focus-ring);
}

.image-viewer__button :deep(svg) {
  width: var(--size-icon-md);
  height: var(--size-icon-md);
}

.image-viewer__stage {
  position: relative;
  display: flex;
  flex: 1;
  align-items: center;
  justify-content: center;
  min-height: 0;
  overflow: hidden;
  touch-action: none;
  user-select: none;
}

.image-viewer[data-zoomed] .image-viewer__stage {
  cursor: grab;
}

.image-viewer__frame {
  flex: none;
  transition:
    transform 0.2s ease-out,
    opacity 0.2s ease-out;
  will-change: transform;
}

.image-viewer__frame--moving {
  transition: none;
}

.image-viewer__picture {
  width: 100%;
  height: 100%;
  background: transparent;
  pointer-events: none;
}

.image-viewer__nav {
  position: absolute;
  top: 50%;
  transform: translateY(-50%);
}

.image-viewer__nav--previous {
  left: var(--space-3);
}

.image-viewer__nav--next {
  right: var(--space-3);
}

.image-viewer__caption {
  max-width: var(--size-measure);
  margin: 0 auto;
  padding: var(--space-2) var(--space-4) var(--space-4);
  font-size: var(--font-size-sm);
  text-align: center;
}

@keyframes image-viewer-in {
  from {
    opacity: 0;
  }
}

@media (prefers-reduced-motion: reduce) {
  .image-viewer,
  .image-viewer__frame {
    animation: none;
    transition: none;
  }
}
</style>

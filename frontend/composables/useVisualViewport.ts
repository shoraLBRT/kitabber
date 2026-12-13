// The part of the window the reader sees (E05-10, ADR-0047): on a phone the on-screen keyboard covers the bottom of
// the window without making it smaller (iOS Safari, Android Chrome by default), and only the visual viewport shrinks.
// A screen that must stay above the keyboard takes its box from here. Null on the server, until mounted, without
// window.visualViewport and while the page is zoomed in by a pinch (then the box is the zoomed part, not the screen).
// `active` says when the box is needed; while it is false the box is null and the window is not measured.
import { onBeforeUnmount, onMounted, ref, watch, type Ref } from 'vue'

export interface ViewportBox {
  /** Pixels from the top of the window to the top of what is seen. */
  top: number
  height: number
  /** The keyboard (or another panel of the system) covers the bottom of the window. */
  keyboard: boolean
}

/** Less than this is the address bar of the browser hiding and showing, not a keyboard. */
export const keyboardMinHeight = 120

export function useVisualViewport(active: () => boolean = () => true): Ref<ViewportBox | null> {
  const box = ref<ViewportBox | null>(null)
  const mounted = ref(false)
  let viewport: VisualViewport | null = null

  const update = () => {
    if (!viewport || viewport.scale > 1.01) {
      box.value = null
      return
    }
    const top = Math.max(0, viewport.offsetTop)
    const height = viewport.height
    const next = { top, height, keyboard: window.innerHeight - height >= keyboardMinHeight }
    const current = box.value
    if (current && current.top === next.top && current.height === next.height) return
    box.value = next
  }

  const start = () => {
    if (viewport) return
    viewport = window.visualViewport ?? null
    if (!viewport) return
    update()
    viewport.addEventListener('resize', update)
    viewport.addEventListener('scroll', update)
  }

  const stop = () => {
    viewport?.removeEventListener('resize', update)
    viewport?.removeEventListener('scroll', update)
    viewport = null
    box.value = null
  }

  // Reading the box makes the browser lay the page out at once: a form that is closed does not, or every comment form of
  // a post would lay the page out while it is being hydrated (#689).
  watch(
    () => mounted.value && active(),
    (on) => (on ? start() : stop()),
    { flush: 'sync' },
  )
  onMounted(() => (mounted.value = true))
  onBeforeUnmount(() => (mounted.value = false))

  return box
}

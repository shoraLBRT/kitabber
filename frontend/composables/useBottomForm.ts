// A form pinned to the bottom of a phone's screen, right above the keyboard (E09-16, ADR-0226): the comment form and the
// reply. One form at a time is there: the one the person opened or wrote in last (`claim`); narrower than 640 px it is
// pinned, wider it stays where it stands in the page, and the same element moves between the two, so the text, the caret
// and the focus stay. Its box is the visible part of the window (useVisualViewport, ADR-0047), the form at its end.
// The shell reads `useBottomFormState`: the bottom bar, the action panel and the cookie banner make way, the toasts rise,
// and the end of the page gets room to be scrolled out from under the form. The state is set only in the browser, so one
// for the module never mixes server requests; a form that closes or leaves the page takes it all back.
import { computed, nextTick, onBeforeUnmount, readonly, ref, watch, type Ref } from 'vue'
import { headerRevealTop } from './useHideOnScroll'
import { phoneQuery, useMediaQuery } from './useMediaQuery'
import { useVisualViewport } from './useVisualViewport'

const owner = ref<string | null>(null)
const pinnedId = ref<string | null>(null)
/** Pixels from the bottom of the window to the top of the pinned form. */
const cover = ref(0)
/** Pixels the form and the keyboard take together, wherever the visible part is moved to. */
const room = ref(0)

const state = { pinned: readonly(pinnedId), cover: readonly(cover), room: readonly(room) }

export function useBottomFormState() {
  return state
}

/** Another field of the page is being written in: the pinned form makes way for it. */
export function releaseBottomForm(): void {
  owner.value = null
}

/** Between the pinned form and what it answers, in pixels. */
const gap = 8

export function useBottomForm(options: {
  id: Readonly<Ref<string>>
  open: Readonly<Ref<boolean>>
  /** The form itself, inside the box `style` is for. */
  panel: Readonly<Ref<HTMLElement | undefined>>
  /** What the form answers, in the window's coordinates: it is kept in sight over the form. */
  subject: () => { top: number; bottom: number } | null
  /** Another form took the place, or another field the focus. */
  leave: () => void
}) {
  const isPhone = useMediaQuery(phoneQuery)
  // The box is measured only while the form is open on a phone: the only time it can be pinned (#689).
  const viewport = useVisualViewport(() => options.open.value && isPhone.value)
  const pinned = computed(() => options.open.value && isPhone.value && owner.value === options.id.value)
  const keyboard = computed(() => pinned.value && !!viewport.value?.keyboard)
  const height = ref(0)
  const style = computed(() => {
    const view = viewport.value
    if (!pinned.value || !view) return undefined
    return {
      top: `${view.top}px`,
      height: `${view.height}px`,
      bottom: 'auto',
      '--bottom-form-free': `${Math.max(0, view.height - height.value)}px`,
    }
  })

  let observer: ResizeObserver | undefined
  // Where the top of the form was: what was in sight over it stays in sight when the form or the keyboard grows.
  let edge = 0
  let opening = false

  function place(): number {
    const rect = options.panel.value!.getBoundingClientRect()
    cover.value = Math.max(0, Math.round(window.innerHeight - rect.top))
    // The browser brings a focused control, and a comment a link leads to, clear of the form (WCAG 2.4.11).
    document.documentElement.style.scrollPaddingBottom = `${cover.value}px`
    return rect.top
  }

  async function settle() {
    await nextTick()
    if (!pinned.value || !options.panel.value) return
    height.value = options.panel.value.offsetHeight
    room.value = height.value + (viewport.value ? Math.max(0, window.innerHeight - viewport.value.height) : 0)
    // The room at the end of the page is drawn before the page is scrolled into it.
    await nextTick()
    if (!pinned.value || !options.panel.value) return
    const top = place()
    const subject = options.subject()
    const seenFrom = (viewport.value?.top ?? 0) + headerRevealTop
    if (subject && (opening || (subject.bottom <= edge && subject.bottom > seenFrom))) {
      const below = subject.bottom + gap - top
      if (below > 0) window.scrollBy({ top: below, behavior: 'instant' })
      else if (subject.bottom <= seenFrom)
        window.scrollBy({ top: subject.top - seenFrom, behavior: 'instant' })
    }
    opening = false
    edge = top
  }

  function unpin() {
    observer?.disconnect()
    observer = undefined
    if (pinnedId.value !== options.id.value) return
    pinnedId.value = null
    cover.value = 0
    room.value = 0
    document.documentElement.style.scrollPaddingBottom = ''
  }

  watch(
    pinned,
    (now) => {
      if (!now) {
        unpin()
        return
      }
      pinnedId.value = options.id.value
      opening = true
      void settle()
    },
    { flush: 'sync' },
  )
  watch(
    [pinned, options.panel],
    ([now, panel]) => {
      observer?.disconnect()
      if (!now || !panel || typeof ResizeObserver === 'undefined') return
      observer = new ResizeObserver(() => void settle())
      observer.observe(panel)
    },
    { flush: 'post' },
  )
  watch(
    () => viewport.value?.height,
    () => pinned.value && void settle(),
  )
  // The visible part moved over the page (iOS): the form follows, the page is left to the finger.
  watch(
    () => viewport.value?.top,
    () => {
      if (pinned.value && options.panel.value) edge = place()
    },
    { flush: 'post' },
  )
  watch(options.open, (open) => {
    if (!open && owner.value === options.id.value) owner.value = null
  })
  watch(owner, (_, before) => {
    if (before === options.id.value && owner.value !== before && options.open.value && isPhone.value)
      options.leave()
  })
  // Turned to a wide screen while being written in: the field is in the page again, perhaps far from what is seen.
  watch(
    isPhone,
    (phone) => {
      const focused = document.activeElement
      if (!phone && focused && options.panel.value?.contains(focused))
        focused.scrollIntoView({ block: 'nearest' })
    },
    { flush: 'post' },
  )

  onBeforeUnmount(() => {
    unpin()
    if (owner.value === options.id.value) owner.value = null
  })

  return {
    isPhone,
    pinned,
    keyboard,
    style,
    claim: () => {
      owner.value = options.id.value
    },
    /** Another form is being written in at the bottom of the screen. */
    taken: () => isPhone.value && pinnedId.value !== null && pinnedId.value !== options.id.value,
  }
}

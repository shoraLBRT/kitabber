// A long press with a finger (E13-05, spec section 5: on a phone an action menu is a bottom sheet): a finger held for half
// a second calls `pressed`; moving it first is a scroll. The click some browsers send as the finger lifts is not a press on
// what lies under it, so it is dropped, and the browser's own long-press menu gives way to ours.
import { onBeforeUnmount } from 'vue'

const longPress = 500
const slack = 10
/** The click of a lifted finger comes within this time (ms). */
const clickAfter = 100

function drop(event: Event) {
  event.preventDefault()
  event.stopPropagation()
}

export function useLongPress<T>(pressed: (target: T) => void) {
  let timer: ReturnType<typeof setTimeout> | undefined
  let start: { x: number; y: number } | null = null
  let held = false

  function dropClicks() {
    window.addEventListener('click', drop, true)
    // A new press anywhere is the person's own.
    window.addEventListener('pointerdown', letClicks, true)
  }

  function letClicks() {
    window.removeEventListener('click', drop, true)
    window.removeEventListener('pointerdown', letClicks, true)
  }

  function end() {
    clearTimeout(timer)
    start = null
    if (held) setTimeout(letClicks, clickAfter)
    held = false
  }

  function down(event: PointerEvent, target: T) {
    end()
    letClicks()
    if (event.pointerType !== 'touch') return
    start = { x: event.clientX, y: event.clientY }
    timer = setTimeout(() => {
      held = true
      dropClicks()
      pressed(target)
    }, longPress)
  }

  function move(event: PointerEvent) {
    if (start && !held && Math.hypot(event.clientX - start.x, event.clientY - start.y) > slack) end()
  }

  function contextmenu(event: Event) {
    if (start) event.preventDefault()
  }

  onBeforeUnmount(() => {
    end()
    letClicks()
  })
  return { down, move, end, contextmenu }
}

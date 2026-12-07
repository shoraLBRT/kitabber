// A long press with a finger (E13-05, spec section 5: on a phone an action menu is a bottom sheet): a finger held for half
// a second calls `pressed`; moving it first is a scroll. The click some browsers send when the finger lifts is not a press
// on what lies under it, so it is dropped, and the browser's own long-press menu gives way to ours.
import { onBeforeUnmount } from 'vue'

const longPress = 500
const slack = 10

export function useLongPress<T>(pressed: (target: T) => void) {
  let timer: ReturnType<typeof setTimeout> | undefined
  let start: { x: number; y: number } | null = null
  let swallow = false

  function end() {
    clearTimeout(timer)
    start = null
  }

  function down(event: PointerEvent, target: T) {
    swallow = false
    end()
    if (event.pointerType !== 'touch') return
    start = { x: event.clientX, y: event.clientY }
    timer = setTimeout(() => {
      swallow = true
      pressed(target)
    }, longPress)
  }

  function move(event: PointerEvent) {
    if (start && Math.hypot(event.clientX - start.x, event.clientY - start.y) > slack) end()
  }

  function click(event: MouseEvent) {
    if (!swallow) return
    swallow = false
    event.preventDefault()
    event.stopPropagation()
  }

  function contextmenu(event: Event) {
    if (start || swallow) event.preventDefault()
  }

  onBeforeUnmount(end)
  return { down, move, end, click, contextmenu }
}

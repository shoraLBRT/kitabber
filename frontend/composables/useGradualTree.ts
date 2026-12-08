// Draws a long comment tree in parts (#449, ADR-0235): a thousand comments mounted at once froze the page for seconds on a
// slow machine. The first part, more than a screen of comments, comes at once; the rest follow in document order, each in
// a task of its own, so between them the browser paints and answers a press. Only a tree just read is drawn this way: once
// whole, what is added to it shows at once. A page in the background has no one to freeze for and is drawn whole.
import { computed, nextTick, onBeforeUnmount, ref, watch, type Ref } from 'vue'
import { firstComments, nestComments, type Comment } from '../api/comments'

/** How many comments one part adds. */
export const treePart = 25

export function useGradualTree(comments: Readonly<Ref<readonly Comment[]>>) {
  /** How many comments are drawn, counted in document order; all of them once the tree is whole. */
  const drawn = ref(Infinity)
  const roots = computed(() => nestComments(comments.value))
  const whole = computed(() => drawn.value >= comments.value.length)
  const shown = computed(() => (whole.value ? roots.value : firstComments(roots.value, drawn.value)))

  let timer: ReturnType<typeof setTimeout> | undefined
  let waiting: { id: string; resolve: () => void }[] = []

  const inBackground = () => typeof document === 'undefined' || document.hidden

  function isDrawn(id: string): boolean {
    if (whole.value) return true
    const at = comments.value.findIndex((comment) => comment.id === id)
    return at < drawn.value
  }

  /** Answers those who wait for a comment, once the part that holds it is in the page. */
  async function answer() {
    await nextTick()
    const ready = waiting.filter(({ id }) => isDrawn(id))
    waiting = waiting.filter((one) => !ready.includes(one))
    for (const { resolve } of ready) resolve()
  }

  function next() {
    clearTimeout(timer)
    if (whole.value) {
      drawn.value = Infinity
      return
    }
    timer = setTimeout(() => {
      drawn.value = inBackground() ? Infinity : drawn.value + treePart
      void answer()
      next()
    })
  }

  watch(
    () => comments.value.length,
    (length, before = 0) => {
      if (before === 0) drawn.value = inBackground() ? Infinity : treePart
      // What came meanwhile must not push a comment already drawn out of the page.
      else drawn.value += Math.max(0, length - before)
      next()
      void answer()
    },
    { immediate: true, flush: 'sync' },
  )

  onBeforeUnmount(() => {
    clearTimeout(timer)
    for (const { resolve } of waiting) resolve()
    waiting = []
  })

  /** Resolves once the comment is in the page; at once when the tree does not hold it. */
  function whenDrawn(id: string): Promise<void> {
    return new Promise((resolve) => {
      waiting.push({ id, resolve })
      void answer()
    })
  }

  return { roots, shown, whole, whenDrawn }
}

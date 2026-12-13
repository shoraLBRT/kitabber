// Deferred hydration (#689, ADR-0264): the server renders a part of the page with the rest, but the browser makes it
// live a moment later, in a task of its own, once the main thread is idle. Vue hydrates the whole page in one task, and
// on a slow phone that task alone blocked the main thread for 300 ms; parts the reader does not use in the first
// moment (the menu hidden on a phone, the bottom bar, the cookie banner, the text of a post, the comments) are split off
// it, so no task is long. Until its turn the part shows what the server drew; a change of its props before then draws
// it anew in the browser (Vue's lazy hydration). The component stays in the chunk that imports it: no extra request.
import { defineAsyncComponent, hydrateOnIdle, type Component, type HydrationStrategy } from 'vue'

/** The longest wait for an idle moment: past it the part hydrates anyway. */
export const deferredHydrationTimeout = 2000

/**
 * Where the browser keeps the number of parts still waiting for their hydration: the e2e tests wait for it to come to
 * zero before they act (e2e/fixtures.ts, waitForHydration).
 */
export const pendingHydrationsName = 'app.pendingHydrations'
export const pendingHydrationsKey = Symbol.for(pendingHydrationsName)

type PendingHolder = { [pendingHydrationsKey]?: number }

function count(change: number): void {
  const holder = globalThis as PendingHolder
  holder[pendingHydrationsKey] = (holder[pendingHydrationsKey] ?? 0) + change
}

/** The number of parts of the page still waiting for their hydration. */
export function pendingHydrations(): number {
  return (globalThis as PendingHolder)[pendingHydrationsKey] ?? 0
}

/** Hydrates when the main thread is idle, and counts the wait. */
export const whenIdle: HydrationStrategy = (hydrate, forEachElement) => {
  let waiting = true
  count(1)
  const done = () => {
    if (!waiting) return
    waiting = false
    count(-1)
  }
  const cancel = hydrateOnIdle(deferredHydrationTimeout)(() => {
    done()
    hydrate()
  }, forEachElement)
  return () => {
    done()
    cancel?.()
  }
}

/** The component, server-rendered as it is, hydrated in a task of its own when the main thread is idle. */
export function deferHydration<T extends Component>(component: T): T {
  const wrapper = defineAsyncComponent({
    loader: () => Promise.resolve(component),
    hydrate: whenIdle,
  })
  // Resolved at once, before any page uses it: rendered in the browser (a page opened in the site, a component test),
  // it draws synchronously like the component itself; only a hydration waits.
  void (wrapper as { __asyncLoader?: () => Promise<unknown> }).__asyncLoader?.()
  return wrapper as unknown as T
}

/**
 * Ends the current task while the page is being hydrated, and does nothing otherwise: awaited in the setup of
 * HydrationBreak, it makes what lies inside hydrate in the next task. Nothing changes between the two: the mounted hooks
 * of the page run once all of it is hydrated, and only then are its data read and its state changed.
 */
export function breakHydration(hydrating: boolean): Promise<void> | undefined {
  if (!hydrating || typeof window === 'undefined') return undefined
  return new Promise((resolve) => setTimeout(resolve, 0))
}

import { afterEach, describe, expect, it, vi } from 'vitest'
import { createSSRApp, defineComponent, h, nextTick, ref } from 'vue'
import { renderToString } from 'vue/server-renderer'
import {
  breakHydration,
  deferHydration,
  deferredHydrationTimeout,
  pendingHydrations,
} from '../utils/deferred-hydration'

// Deferred hydration (#689, ADR-0264): a part is server-rendered with the page and comes alive in a task of its own
// once the main thread is idle; the e2e tests wait for the count of waiting parts to come to zero.

const Counter = defineComponent({
  props: { label: { type: String, required: true } },
  setup(props) {
    const presses = ref(0)
    return () => h('button', { onClick: () => presses.value++ }, `${props.label}: ${presses.value}`)
  },
})

const DeferredCounter = deferHydration(Counter)

const idleMoment = () => new Promise((resolve) => setTimeout(resolve, 100))

describe('deferHydration', () => {
  afterEach(() => {
    vi.restoreAllMocks()
    document.body.innerHTML = ''
  })

  it('renders the part on the server with the rest of the page', async () => {
    const html = await renderToString(
      createSSRApp(() => h('main', [h(DeferredCounter, { label: 'Нравится' })])),
    )
    expect(html).toContain('<button>Нравится: 0</button>')
  })

  it('hydrates the part when the main thread is idle, and counts it until then', async () => {
    const page = () => h('main', [h(DeferredCounter, { label: 'Нравится' })])
    const container = document.createElement('div')
    container.innerHTML = await renderToString(createSSRApp(page))
    document.body.append(container)
    const warn = vi.spyOn(console, 'warn').mockImplementation(() => {})
    const error = vi.spyOn(console, 'error').mockImplementation(() => {})
    const before = pendingHydrations()

    createSSRApp(page).mount(container)
    await nextTick()
    const button = container.querySelector('button')!
    // What the server drew stays, not yet alive.
    button.click()
    await nextTick()
    expect(button.textContent).toBe('Нравится: 0')
    expect(pendingHydrations()).toBe(before + 1)

    // The idle moment of the test's window (requestIdleCallback, or Vue's timer without it).
    await idleMoment()
    expect(pendingHydrations()).toBe(before)
    // The same element came alive: hydrated, not drawn anew.
    expect(container.querySelector('button')).toBe(button)
    button.click()
    await nextTick()
    expect(button.textContent).toBe('Нравится: 1')
    expect([...warn.mock.calls, ...error.mock.calls].join('\n')).not.toMatch(/mismatch/i)
  })

  it('stops counting a part removed before its turn', async () => {
    const shown = ref(true)
    const page = () => h('main', shown.value ? [h(DeferredCounter, { label: 'Нравится' })] : [])
    const container = document.createElement('div')
    container.innerHTML = await renderToString(createSSRApp(page))
    const before = pendingHydrations()
    createSSRApp(page).mount(container)
    await nextTick()
    expect(pendingHydrations()).toBe(before + 1)
    shown.value = false
    await nextTick()
    expect(pendingHydrations()).toBe(before)
  })

  it('waits at most a couple of seconds for an idle moment', () => {
    expect(deferredHydrationTimeout).toBeLessThanOrEqual(2000)
  })
})

describe('breakHydration', () => {
  it('does nothing outside hydration', () => {
    expect(breakHydration(false)).toBeUndefined()
  })

  it('ends the task while the page is being hydrated', async () => {
    vi.useFakeTimers()
    try {
      let resumed = false
      void breakHydration(true)!.then(() => (resumed = true))
      await Promise.resolve()
      expect(resumed).toBe(false)
      await vi.runAllTimersAsync()
      expect(resumed).toBe(true)
    } finally {
      vi.useRealTimers()
    }
  })
})

import { mount } from '@vue/test-utils'
import { afterEach, describe, expect, it, vi } from 'vitest'
import { defineComponent, h, nextTick, ref } from 'vue'
import { useVisualViewport, type ViewportBox } from '../composables/useVisualViewport'

// The visible part of the window (E05-10, ADR-0047) is measured only while it is needed (#689): reading it lays the
// page out at once, and every closed comment form of a post did so while the post was being hydrated.

class FakeViewport extends EventTarget {
  reads = 0
  constructor(private readonly heightValue: number) {
    super()
  }
  get height() {
    this.reads++
    return this.heightValue
  }
  offsetTop = 0
  scale = 1
}

function mountBox(active: () => boolean) {
  let box!: { value: ViewportBox | null }
  const wrapper = mount(
    defineComponent({
      setup() {
        box = useVisualViewport(active)
        return () => h('div')
      },
    }),
  )
  return { wrapper, box }
}

afterEach(() => vi.unstubAllGlobals())

describe('useVisualViewport', () => {
  it('does not measure the window while the box is not needed, and measures it once it is', async () => {
    const viewport = new FakeViewport(500)
    vi.stubGlobal('visualViewport', viewport)
    vi.stubGlobal('innerHeight', 800)
    const needed = ref(false)
    const { wrapper, box } = mountBox(() => needed.value)
    await nextTick()
    expect(box.value).toBeNull()
    expect(viewport.reads).toBe(0)

    needed.value = true
    await nextTick()
    expect(box.value).toEqual({ top: 0, height: 500, keyboard: true })

    needed.value = false
    await nextTick()
    expect(box.value).toBeNull()
    wrapper.unmount()
  })

  it('measures at the mount when the box is needed at once', async () => {
    vi.stubGlobal('visualViewport', new FakeViewport(800))
    vi.stubGlobal('innerHeight', 800)
    const { box } = mountBox(() => true)
    await nextTick()
    expect(box.value).toEqual({ top: 0, height: 800, keyboard: false })
  })
})

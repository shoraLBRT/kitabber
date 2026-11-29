// The full-screen image viewer (E06-05, #126, ADR-0134): the pure maths of fit, zoom, pan, pinch and swipe, and the
// component's dialog — keyboard paging, zoom keys, Esc, the focus trap and the focus returned to the opener.
import { mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it } from 'vitest'
import { nextTick } from 'vue'
import ImageViewer from '../../components/post/ImageViewer.vue'
import type { ViewerPicture } from '../../types/ui'
import {
  clampPan,
  clampZoom,
  distance,
  fitSize,
  viewerMaxZoom,
  midpoint,
  pageTo,
  pinchZoom,
  swipeOf,
  wheelZoom,
  zoomAt,
} from '../../utils/image-viewer'

const stage = { width: 1000, height: 800 }

describe('image viewer maths', () => {
  it('fits the picture inside the screen with its proportions and never enlarges it', () => {
    expect(fitSize({ width: 2000, height: 1000 }, stage)).toEqual({ width: 1000, height: 500 })
    expect(fitSize({ width: 1000, height: 2000 }, stage)).toEqual({ width: 400, height: 800 })
    expect(fitSize({ width: 40, height: 30 }, stage)).toEqual({ width: 40, height: 30 })
    expect(fitSize({ width: 0, height: 30 }, stage)).toEqual({ width: 0, height: 0 })
  })

  it('keeps the scale between 1 and 4', () => {
    expect(clampZoom(0.5)).toBe(1)
    expect(clampZoom(2.5)).toBe(2.5)
    expect(clampZoom(9)).toBe(viewerMaxZoom)
    expect(clampZoom(Number.NaN)).toBe(1)
  })

  it('moves a zoomed picture only as far as its edges reach the screen, and centres it at rest', () => {
    const fitted = { width: 1000, height: 500 }
    // At 2× it is 2000 × 1000: 500 px of play sideways, 100 px up and down.
    expect(clampPan({ scale: 2, x: 900, y: -300 }, fitted, stage)).toEqual({ scale: 2, x: 500, y: -100 })
    expect(clampPan({ scale: 2, x: 120, y: 50 }, fitted, stage)).toEqual({ scale: 2, x: 120, y: 50 })
    expect(clampPan({ scale: 1, x: 120, y: 50 }, fitted, stage)).toEqual({ scale: 1, x: 0, y: 0 })
  })

  it('zooms about a point: the spot under the cursor stays under it', () => {
    const fitted = { width: 1000, height: 800 }
    const at = { x: 200, y: -100 }
    const view = zoomAt({ scale: 1, x: 0, y: 0 }, 2, at, fitted, stage)
    expect(view).toEqual({ scale: 2, x: -200, y: 100 })
    // The spot of the picture under `at`: (at − offset) / scale, the same before and after.
    expect((at.x - view.x) / view.scale).toBe(200)
    expect((at.y - view.y) / view.scale).toBe(-100)
    // Zooming out to rest centres it again.
    expect(zoomAt(view, 1, at, fitted, stage)).toEqual({ scale: 1, x: 0, y: 0 })
  })

  it('zooms in when the wheel turns away, out when it turns back, the same per line as per pixels', () => {
    expect(wheelZoom(1, -100)).toBeGreaterThan(1)
    expect(wheelZoom(2, 100)).toBeLessThan(2)
    expect(wheelZoom(1, 100)).toBe(1)
    expect(wheelZoom(1, -100000)).toBe(viewerMaxZoom)
    expect(wheelZoom(1, -3, 1)).toBeCloseTo(wheelZoom(1, -48, 0))
  })

  it('scales a pinch by how far the fingers moved apart', () => {
    const a = { x: 0, y: 0 }
    const b = { x: 30, y: 40 }
    expect(distance(a, b)).toBe(50)
    expect(midpoint(a, b)).toEqual({ x: 15, y: 20 })
    expect(pinchZoom(1, 100, 200)).toBe(2)
    expect(pinchZoom(2, 100, 50)).toBe(1)
    expect(pinchZoom(3, 100, 400)).toBe(viewerMaxZoom)
    expect(pinchZoom(1.5, 0, 100)).toBe(1.5)
  })

  it('reads a swipe: sideways pages, down closes, short, upward or diagonal is nothing', () => {
    expect(swipeOf(-120, 10)).toBe('next')
    expect(swipeOf(120, -10)).toBe('previous')
    expect(swipeOf(5, 150)).toBe('close')
    expect(swipeOf(-30, 0)).toBeNull()
    expect(swipeOf(0, -150)).toBeNull()
    expect(swipeOf(100, 90)).toBeNull()
  })

  it('pages within the set and stops at either end', () => {
    expect(pageTo(0, 1, 3)).toBe(1)
    expect(pageTo(2, 1, 3)).toBe(2)
    expect(pageTo(0, -1, 3)).toBe(0)
    expect(pageTo(0, 1, 0)).toBe(0)
  })
})

const picture = (n: number): ViewerPicture => ({
  sources: [{ url: `https://img.example/${n}-1920.webp`, width: 1920 }],
  width: 1920,
  height: 1080,
  alt: `Фото ${n} из 3`,
})

describe('ImageViewer', () => {
  let teleports: HTMLElement
  let opener: HTMLButtonElement

  beforeEach(() => {
    teleports = document.createElement('div')
    teleports.id = 'teleports'
    opener = document.createElement('button')
    document.body.append(teleports, opener)
    opener.focus()
  })

  afterEach(() => {
    document.body.innerHTML = ''
    document.body.style.overflow = ''
  })

  const viewer = () => document.querySelector<HTMLElement>('[data-testid="image-viewer"]')
  const press = async (key: string) => {
    viewer()!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true }))
    await nextTick()
  }

  async function mountViewer(pictures: ViewerPicture[], index = 0) {
    const wrapper = mount(ImageViewer, {
      attachTo: document.body,
      props: {
        pictures,
        caption: 'Три <b>прямоугольника</b>',
        open: false,
        index,
        'onUpdate:open': (value: boolean) => wrapper.setProps({ open: value }),
        'onUpdate:index': (value: number) => wrapper.setProps({ index: value }),
      },
    })
    await wrapper.setProps({ open: true })
    await nextTick()
    return wrapper
  }

  it('is a modal dialog with the picture, its alt text, the counter and focus on the close button', async () => {
    const wrapper = await mountViewer([picture(1), picture(2), picture(3)], 1)
    const dialog = viewer()!
    expect(dialog.getAttribute('role')).toBe('dialog')
    expect(dialog.getAttribute('aria-modal')).toBe('true')
    expect(dialog.getAttribute('aria-label')).toBe('Просмотр фото')
    expect(dialog.querySelector('img')!.getAttribute('alt')).toBe('Фото 2 из 3')
    expect(dialog.querySelector('img')!.getAttribute('src')).toBe('https://img.example/2-1920.webp')
    expect(dialog.querySelector('[data-testid="image-viewer-counter"]')!.textContent).toBe('2 из 3')
    expect(dialog.querySelector('.image-viewer__caption')!.innerHTML).toBe('Три <b>прямоугольника</b>')
    expect(document.activeElement?.getAttribute('aria-label')).toBe('Закрыть просмотр')
    expect(document.body.style.overflow).toBe('hidden')
    wrapper.unmount()
  })

  it('pages by the arrow keys and stops at the ends', async () => {
    const wrapper = await mountViewer([picture(1), picture(2), picture(3)])
    await press('ArrowRight')
    expect(wrapper.props('index')).toBe(1)
    await press('ArrowRight')
    await press('ArrowRight')
    expect(wrapper.props('index')).toBe(2)
    expect(viewer()!.querySelector('[aria-label="Следующее фото"]')).toBeNull()
    await press('ArrowLeft')
    expect(wrapper.props('index')).toBe(1)
    wrapper.unmount()
  })

  it('zooms by + and − and starts again from rest on another picture', async () => {
    const wrapper = await mountViewer([picture(1), picture(2)])
    const frame = () => viewer()!.querySelector<HTMLElement>('[data-testid="image-viewer-frame"]')!
    await press('+')
    expect(frame().dataset.scale).toBe('1.50')
    expect(viewer()!.hasAttribute('data-zoomed')).toBe(true)
    await press('-')
    expect(frame().dataset.scale).toBe('1.00')
    await press('+')
    await press('ArrowRight')
    expect(frame().dataset.scale).toBe('1.00')
    wrapper.unmount()
  })

  it('a single photo has no paging', async () => {
    const wrapper = await mountViewer([picture(1)])
    expect(viewer()!.querySelector('[data-testid="image-viewer-counter"]')).toBeNull()
    expect(viewer()!.querySelector('[aria-label="Следующее фото"]')).toBeNull()
    await press('ArrowRight')
    expect(wrapper.props('index')).toBe(0)
    wrapper.unmount()
  })

  it('closes by Esc and gives the focus back to the opener', async () => {
    const wrapper = await mountViewer([picture(1), picture(2)])
    await press('Escape')
    await nextTick()
    expect(wrapper.props('open')).toBe(false)
    expect(viewer()).toBeNull()
    expect(document.activeElement).toBe(opener)
    expect(document.body.style.overflow).toBe('')
    wrapper.unmount()
  })

  it('keeps Tab inside the dialog', async () => {
    const wrapper = await mountViewer([picture(1), picture(2)])
    const buttons = [...viewer()!.querySelectorAll<HTMLButtonElement>('button:not([disabled])')]
    buttons.at(-1)!.focus()
    await press('Tab')
    expect(document.activeElement).toBe(buttons[0])
    wrapper.unmount()
  })
})

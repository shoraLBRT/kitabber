import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { renderToString } from 'vue/server-renderer'
import { createSSRApp, h } from 'vue'

import UiImage from '../../components/ui/UiImage.vue'
import { imageLoopOf } from '../../api/media'
import { adoptAutoplaySetting } from '../../composables/useVideoAutoplay'

// The looping video of an animated GIF (E06-08, ADR-0164): a muted looping video in the picture's box, its poster the
// picture, playing only on the screen and only when autoplay is allowed.
const sources = [
  { url: '/p-320.webp', width: 320 },
  { url: '/p-640.webp', width: 640 },
  { url: '/p-1280.webp', width: 1280 },
]
const loop = { mp4: '/api/v1/media/m/loop/loop.mp4', webm: '/api/v1/media/m/loop/loop.webm' }

let seen: ((records: { isIntersecting: boolean }[]) => void) | null
let played: number
let paused: number

beforeEach(() => {
  seen = null
  played = 0
  paused = 0
  vi.stubGlobal(
    'IntersectionObserver',
    class {
      constructor(callback: (records: { isIntersecting: boolean }[]) => void) {
        seen = callback
      }
      observe() {}
      disconnect() {}
    },
  )
  vi.spyOn(HTMLMediaElement.prototype, 'play').mockImplementation(() => {
    played++
    return Promise.resolve()
  })
  vi.spyOn(HTMLMediaElement.prototype, 'pause').mockImplementation(() => {
    paused++
  })
})

afterEach(() => {
  adoptAutoplaySetting(null)
  vi.unstubAllGlobals()
  vi.restoreAllMocks()
})

const mountLoop = (props: Record<string, unknown> = {}) =>
  mount(UiImage, { props: { sources, width: 320, height: 200, alt: 'Кот', loop, ...props } })

describe('UiImage with a loop', () => {
  it('draws a muted looping video with the WebM first and the picture as its poster', () => {
    const video = mountLoop().get('video')
    expect(video.attributes()).toMatchObject({
      loop: '',
      playsinline: '',
      preload: 'none',
      poster: '/p-640.webp',
      role: 'img',
      'aria-label': 'Кот',
      width: '320',
      height: '200',
    })
    expect((video.element as HTMLVideoElement).muted).toBe(true)
    expect(video.findAll('source').map((s) => [s.attributes('type'), s.attributes('src')])).toEqual([
      ['video/webm', loop.webm],
      ['video/mp4', loop.mp4],
    ])
  })

  it('offers only the MP4 without a WebM', () => {
    const video = mountLoop({ loop: { mp4: loop.mp4, webm: null } }).get('video')
    expect(video.findAll('source').map((s) => s.attributes('type'))).toEqual(['video/mp4'])
  })

  it('plays while on the screen with autoplay allowed, and stops when it leaves', async () => {
    adoptAutoplaySetting(true)
    const wrapper = mountLoop()
    expect(wrapper.get('video').attributes('autoplay')).toBeUndefined()

    seen?.([{ isIntersecting: true }])
    await flushPromises()
    expect(wrapper.get('video').attributes('autoplay')).toBe('')
    expect(wrapper.get('video').attributes('data-playing')).toBe('true')
    expect(played).toBe(1)

    seen?.([{ isIntersecting: false }])
    await flushPromises()
    expect(paused).toBe(1)
    expect(wrapper.get('video').attributes('autoplay')).toBeUndefined()
  })

  it('stays on the poster with the setting off or with reduced motion', async () => {
    adoptAutoplaySetting(false)
    const off = mountLoop()
    seen?.([{ isIntersecting: true }])
    await flushPromises()
    expect(off.get('video').attributes('autoplay')).toBeUndefined()

    adoptAutoplaySetting(true)
    vi.spyOn(window, 'matchMedia').mockReturnValue({ matches: true } as unknown as MediaQueryList)
    const reduced = mountLoop()
    seen?.([{ isIntersecting: true }])
    await flushPromises()
    expect(reduced.get('video').attributes('data-playing')).toBe('false')
    expect(played).toBe(0)
  })

  it('never plays in the server HTML, and is a picture without a loop', async () => {
    adoptAutoplaySetting(true)
    const html = await renderToString(
      createSSRApp({ render: () => h(UiImage, { sources, width: 4, height: 3, alt: '', loop }) }),
    )
    expect(html).toContain('<video')
    expect(html).not.toContain('autoplay')
    expect(mountLoop({ loop: null }).find('video').exists()).toBe(false)
  })

  it('makes the API paths links from the API base', () => {
    expect(
      imageLoopOf({ mp4Url: '/api/v1/media/m/loop/loop.mp4', webmUrl: null }, 'https://api.example'),
    ).toEqual({
      mp4: 'https://api.example/api/v1/media/m/loop/loop.mp4',
      webm: null,
    })
    expect(imageLoopOf(null, '')).toBeNull()
  })
})

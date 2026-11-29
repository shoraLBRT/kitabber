// The video player (E06-07, #128, ADR-0137): the qualities of a master playlist, which video plays by itself as the
// page scrolls, the time of the controls, and the component — a video still processed, play and pause, the sound,
// the quality menu by mouse and keyboard, and the autoplay setting of a feed.
import { flushPromises, mount } from '@vue/test-utils'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import VideoPlayer from '../../components/post/VideoPlayer.vue'
import { adoptAutoplaySetting, autoplayAllowed } from '../../composables/useVideoAutoplay'
import {
  autoplayDecisions,
  formatVideoTime,
  parseMasterPlaylist,
  type PlayerView,
} from '../../utils/video-player'

// The master playlist as VideoLadder.MasterPlaylist writes it (ADR-0135).
const master = [
  '#EXTM3U',
  '#EXT-X-VERSION:3',
  '#EXT-X-STREAM-INF:BANDWIDTH=896000,RESOLUTION=640x360,NAME="360p"',
  '360p.m3u8',
  '#EXT-X-STREAM-INF:BANDWIDTH=2928000,RESOLUTION=1280x720,NAME="720p"',
  '720p.m3u8',
  '#EXT-X-STREAM-INF:BANDWIDTH=5160000,RESOLUTION=1920x1080,NAME="1080p"',
  '1080p.m3u8',
  '',
].join('\n')

const masterUrl = 'http://api.test/api/v1/media/m-1/video/master.m3u8'

describe('the qualities of a master playlist', () => {
  it('lists them best first with their playlists next to the master', () => {
    expect(parseMasterPlaylist(master, masterUrl)).toEqual([
      {
        name: '1080p',
        height: 1080,
        bandwidth: 5160000,
        url: 'http://api.test/api/v1/media/m-1/video/1080p.m3u8',
      },
      {
        name: '720p',
        height: 720,
        bandwidth: 2928000,
        url: 'http://api.test/api/v1/media/m-1/video/720p.m3u8',
      },
      {
        name: '360p',
        height: 360,
        bandwidth: 896000,
        url: 'http://api.test/api/v1/media/m-1/video/360p.m3u8',
      },
    ])
  })

  it('resolves against a master on the site, keeps absolute playlists and names by the shorter side', () => {
    const text = [
      '#EXTM3U',
      '#EXT-X-STREAM-INF:BANDWIDTH=900000,CODECS="avc1.4d401e,mp4a.40.2",RESOLUTION=720x1280',
      'portrait.m3u8',
      '#EXT-X-STREAM-INF:BANDWIDTH=500000,RESOLUTION=480x854',
      'https://cdn.test/a.m3u8',
      '#EXT-X-STREAM-INF:BANDWIDTH=400000,RESOLUTION=480x854',
      'duplicate.m3u8',
    ].join('\r\n')
    expect(parseMasterPlaylist(text, '/api/v1/media/m-1/video/master.m3u8')).toEqual([
      { name: '720p', height: 720, bandwidth: 900000, url: '/api/v1/media/m-1/video/portrait.m3u8' },
      { name: '480p', height: 480, bandwidth: 500000, url: 'https://cdn.test/a.m3u8' },
    ])
  })

  it('gives none for what is not a master playlist', () => {
    expect(parseMasterPlaylist('', masterUrl)).toEqual([])
    expect(parseMasterPlaylist('<html>', masterUrl)).toEqual([])
    expect(parseMasterPlaylist('#EXTM3U\n#EXTINF:4,\nseg0.ts\n', masterUrl)).toEqual([])
  })
})

const player = (id: number, change: Partial<PlayerView> = {}): PlayerView => ({
  id,
  ratio: 0,
  top: id * 1000,
  feed: true,
  playing: false,
  autoplayed: false,
  held: false,
  available: true,
  ...change,
})

describe('which video plays by itself', () => {
  it('starts the most visible feed video at least half on screen, the upper one of a tie', () => {
    expect(autoplayDecisions([player(1, { ratio: 0.6 }), player(2, { ratio: 0.9 })], true)).toEqual({
      play: [2],
      pause: [],
    })
    expect(autoplayDecisions([player(1, { ratio: 1 }), player(2, { ratio: 1 })], true).play).toEqual([1])
    expect(autoplayDecisions([player(1, { ratio: 0.4 })], true).play).toEqual([])
  })

  it('stops an autoplayed video under half on screen and when another takes its turn', () => {
    expect(autoplayDecisions([player(1, { ratio: 0.3, playing: true, autoplayed: true })], true)).toEqual({
      play: [],
      pause: [1],
    })
    expect(
      autoplayDecisions(
        [player(1, { ratio: 0.5, playing: true, autoplayed: true }), player(2, { ratio: 1 })],
        true,
      ),
    ).toEqual({ play: [2], pause: [1] })
    // Still the best: it keeps playing and nothing new starts.
    expect(
      autoplayDecisions(
        [player(1, { ratio: 0.8, playing: true, autoplayed: true }), player(2, { ratio: 0.6 })],
        true,
      ),
    ).toEqual({ play: [], pause: [] })
  })

  it('plays nothing by itself with the setting off, but still stops what leaves the screen', () => {
    expect(autoplayDecisions([player(1, { ratio: 1 })], false)).toEqual({ play: [], pause: [] })
    expect(
      autoplayDecisions([player(1, { ratio: 0.2, playing: true, autoplayed: true })], false).pause,
    ).toEqual([1])
  })

  it('leaves the person’s choice alone: their video plays until it leaves the screen, a paused one stays paused', () => {
    expect(
      autoplayDecisions([player(1, { ratio: 0.3, playing: true }), player(2, { ratio: 1 })], true),
    ).toEqual({
      play: [],
      pause: [],
    })
    expect(autoplayDecisions([player(1, { ratio: 0, playing: true })], true).pause).toEqual([1])
    expect(autoplayDecisions([player(1, { ratio: 1, held: true })], true).play).toEqual([])
  })

  it('never starts a video of a post page, one being processed or one that failed', () => {
    expect(autoplayDecisions([player(1, { ratio: 1, feed: false })], true).play).toEqual([])
    expect(autoplayDecisions([player(1, { ratio: 1, available: false })], true).play).toEqual([])
  })
})

describe('the time of the controls', () => {
  it('is minutes and seconds, with hours from an hour', () => {
    expect(formatVideoTime(0)).toBe('0:00')
    expect(formatVideoTime(65.7)).toBe('1:05')
    expect(formatVideoTime(3723)).toBe('1:02:03')
    expect(formatVideoTime(Number.NaN)).toBe('0:00')
  })
})

describe('the autoplay setting', () => {
  afterEach(() => adoptAutoplaySetting(null))

  it('is off until the setting is known, and off with reduced motion', () => {
    expect(autoplayAllowed()).toBe(false)
    adoptAutoplaySetting(true)
    expect(autoplayAllowed()).toBe(true)
    const matchMedia = vi
      .spyOn(window, 'matchMedia')
      .mockReturnValue({ matches: true } as unknown as MediaQueryList)
    expect(autoplayAllowed()).toBe(false)
    matchMedia.mockRestore()
    adoptAutoplaySetting(false)
    expect(autoplayAllowed()).toBe(false)
  })
})

describe('VideoPlayer', () => {
  let playing: HTMLMediaElement[]

  beforeEach(() => {
    playing = []
    vi.spyOn(HTMLMediaElement.prototype, 'canPlayType').mockReturnValue('maybe')
    vi.spyOn(HTMLMediaElement.prototype, 'play').mockImplementation(function (this: HTMLMediaElement) {
      playing.push(this)
      this.dispatchEvent(new Event('play'))
      return Promise.resolve()
    })
    vi.spyOn(HTMLMediaElement.prototype, 'pause').mockImplementation(function (this: HTMLMediaElement) {
      this.dispatchEvent(new Event('pause'))
    })
  })

  afterEach(() => {
    vi.restoreAllMocks()
    adoptAutoplaySetting(null)
  })

  function serve(status: number, body = master) {
    return vi.spyOn(globalThis, 'fetch').mockResolvedValue(new Response(body, { status }))
  }

  const mountPlayer = (feed = false) =>
    mount(VideoPlayer, {
      props: { master: masterUrl, poster: 'http://api.test/poster.jpg', feed },
      attachTo: document.body,
    })

  it('shows the poster and loads nothing until it is played', () => {
    const fetch = serve(200)
    const wrapper = mountPlayer()
    expect(wrapper.get('[data-testid="post-video-poster"]').attributes('src')).toBe(
      'http://api.test/poster.jpg',
    )
    expect(wrapper.attributes('data-state')).toBe('idle')
    expect(fetch).not.toHaveBeenCalled()
    wrapper.unmount()
  })

  it('says a video still being processed is not ready', async () => {
    serve(404, '')
    const wrapper = mountPlayer()
    await wrapper.get('[data-testid="video-player-start"]').trigger('click')
    await flushPromises()
    expect(wrapper.attributes('data-state')).toBe('processing')
    expect(wrapper.get('[role="status"]').text()).toBe('Видео ещё обрабатывается. Загляните чуть позже.')
    expect(playing).toEqual([])
    wrapper.unmount()
  })

  it('names a failure and plays again on «Повторить»', async () => {
    const fetch = serve(500, '')
    const wrapper = mountPlayer()
    await wrapper.get('[data-testid="video-player-start"]').trigger('click')
    await flushPromises()
    expect(wrapper.get('[role="alert"]').text()).toContain('Не удалось воспроизвести видео.')
    fetch.mockResolvedValue(new Response(master, { status: 200 }))
    await wrapper.get('[role="alert"] button').trigger('click')
    await flushPromises()
    expect(wrapper.attributes('data-state')).toBe('ready')
    expect(wrapper.attributes('data-playing')).toBe('true')
    wrapper.unmount()
  })

  it('plays with sound when pressed, pauses, and turns the sound off and on', async () => {
    serve(200)
    const wrapper = mountPlayer()
    await wrapper.get('[data-testid="video-player-start"]').trigger('click')
    await flushPromises()
    const video = wrapper.get('video').element as HTMLVideoElement
    expect(video.getAttribute('src')).toBe(masterUrl)
    expect(wrapper.attributes('data-playing')).toBe('true')
    expect(wrapper.attributes('data-muted')).toBe('false')
    expect(wrapper.find('[data-testid="post-video-poster"]').exists()).toBe(false)

    const toggle = wrapper.get('[data-testid="video-player-toggle"]')
    expect(toggle.attributes('aria-label')).toBe('Пауза')
    await toggle.trigger('click')
    expect(wrapper.attributes('data-playing')).toBe('false')
    expect(toggle.attributes('aria-label')).toBe('Смотреть')

    const mute = wrapper.get('[data-testid="video-player-mute"]')
    await mute.trigger('click')
    expect(video.muted).toBe(true)
    expect(mute.attributes('aria-label')).toBe('Включить звук')
    wrapper.unmount()
  })

  it('switches the quality from the menu and back to «Авто», by keyboard too', async () => {
    serve(200)
    const wrapper = mountPlayer()
    await wrapper.get('[data-testid="video-player-start"]').trigger('click')
    await flushPromises()
    const button = wrapper.get('[data-testid="video-player-quality"]')
    expect(button.attributes('aria-label')).toBe('Качество: Авто')
    await button.trigger('click')
    await flushPromises()
    const items = wrapper.findAll('[role="menuitemradio"]')
    expect(items.map((item) => item.text())).toEqual(['Авто', '1080p', '720p', '360p'])
    expect(document.activeElement).toBe(items[0]!.element)

    await items[2]!.trigger('click')
    const video = wrapper.get('video').element as HTMLVideoElement
    expect(video.getAttribute('src')).toBe('http://api.test/api/v1/media/m-1/video/720p.m3u8')
    expect(wrapper.attributes('data-quality')).toBe('720p')
    expect(wrapper.find('[role="menu"]').exists()).toBe(false)
    expect(document.activeElement).toBe(button.element)

    await button.trigger('click')
    await flushPromises()
    const menu = wrapper.get('[role="menu"]')
    expect(document.activeElement?.textContent?.trim()).toBe('720p')
    await menu.trigger('keydown', { key: 'ArrowDown' })
    expect(document.activeElement?.textContent?.trim()).toBe('360p')
    await menu.trigger('keydown', { key: 'ArrowDown' })
    expect(document.activeElement?.textContent?.trim()).toBe('Авто')
    ;(document.activeElement as HTMLElement).click()
    await flushPromises()
    expect(video.getAttribute('src')).toBe(masterUrl)
    expect(wrapper.attributes('data-quality')).toBe('auto')

    await button.trigger('click')
    await flushPromises()
    await wrapper.get('[role="menu"]').trigger('keydown', { key: 'Escape' })
    expect(wrapper.find('[role="menu"]').exists()).toBe(false)
    expect(document.activeElement).toBe(button.element)
    wrapper.unmount()
  })

  it('in a feed shows whether autoplay is on by the setting', async () => {
    const wrapper = mountPlayer(true)
    expect(wrapper.attributes('data-autoplay')).toBe('pending')
    adoptAutoplaySetting(true)
    await flushPromises()
    expect(wrapper.attributes('data-autoplay')).toBe('on')
    adoptAutoplaySetting(false)
    await flushPromises()
    expect(wrapper.attributes('data-autoplay')).toBe('off')
    wrapper.unmount()
  })

  it('a press on a video playing muted by itself turns its sound on', async () => {
    serve(200)
    const wrapper = mountPlayer(true)
    await (wrapper.vm as unknown as { play(origin: 'page'): Promise<void> }).play('page')
    await flushPromises()
    expect(wrapper.attributes('data-playing')).toBe('true')
    expect(wrapper.attributes('data-muted')).toBe('true')
    await wrapper.get('video').trigger('click')
    expect(wrapper.attributes('data-muted')).toBe('false')
    expect(wrapper.attributes('data-playing')).toBe('true')
    await wrapper.get('video').trigger('click')
    expect(wrapper.attributes('data-playing')).toBe('false')
    wrapper.unmount()
  })
})

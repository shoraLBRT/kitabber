import type { API, BlockAPI, BlockToolConstructorOptions } from '@editorjs/editorjs'
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest'
import { VideoTool, type VideoData } from '../../editor/video'
import {
  silenceBeforeAsking,
  videoMessages,
  type VideoConfig,
  type VideoProgress,
  type VideoUpload,
} from '../../editor/video-processing'
import { isEmptyDocument, toPostDocument } from '../../editor/document'
import { isVideoState, videoProgressOf, type VideoState } from '../../api/media'

// E06-14: the «Видео» block — the upload, the processing from the realtime events and from the server after the
// upload, a reconnect or a long silence, the poster of a ready video, the reasons of a failure with «Повторить», «Заменить» and «Удалить», and the
// document that keeps only a video that is not failed.

const progress = (media: string, patch: Partial<VideoProgress> = {}): VideoProgress => ({
  media,
  status: 'processing',
  progress: 0,
  failure: null,
  poster: null,
  width: null,
  height: null,
  ...patch,
})

function deferred<T>() {
  let resolve!: (value: T) => void
  const promise = new Promise<T>((done) => (resolve = done))
  return { promise, resolve }
}

function tool(config: Partial<VideoConfig> = {}, data: Partial<VideoData> = {}) {
  const dispatchChange = vi.fn()
  const remove = vi.fn()
  const listeners: { onProgress: (p: VideoProgress) => void; onReconnect: () => void }[] = []
  const stop = vi.fn()
  const api = {
    blocks: { getBlockIndex: () => 3, getCurrentBlockIndex: () => 3, insert: vi.fn(), delete: remove },
    caret: { setToBlock: vi.fn() },
  } as unknown as API
  const instance = new VideoTool({
    data,
    api,
    block: { id: 'v1', dispatchChange } as unknown as BlockAPI,
    readOnly: false,
    config: {
      upload: async (file: File): Promise<VideoUpload> => ({
        status: 'uploaded',
        media: `m-${file.name}`,
        video: progress(`m-${file.name}`, { status: 'pending' }),
      }),
      state: async () => null,
      follow: (onProgress, onReconnect) => {
        listeners.push({ onProgress, onReconnect })
        return stop
      },
      ...config,
    },
  } as BlockToolConstructorOptions<Partial<VideoData>, VideoConfig>)
  const element = instance.render()
  document.body.append(element)
  const emit = (p: VideoProgress) => listeners.forEach((listener) => listener.onProgress(p))
  const reconnect = () => listeners.forEach((listener) => listener.onReconnect())
  return { instance, element, dispatchChange, remove, emit, reconnect, stop, listeners }
}

const file = (name = 'clip.mp4') => new File(['x'], name, { type: 'video/mp4' })
const status = (element: HTMLElement) => element.querySelector<HTMLElement>('.ce-video__status')!
const buttons = (element: HTMLElement) =>
  [...element.querySelectorAll<HTMLButtonElement>('.ce-video__actions button')].map((b) => b.dataset.testid)
const flush = () => new Promise((resolve) => setTimeout(resolve, 0))

afterEach(() => document.body.replaceChildren())

describe('VideoTool', () => {
  it('uploads, shows the processing in percent from the events and then the poster', async () => {
    const upload = deferred<VideoUpload>()
    const { instance, element, emit, dispatchChange } = tool({ upload: () => upload.promise })
    expect(element.dataset.state).toBe('empty')

    const done = instance.uploadFile(file())
    expect(element.dataset.state).toBe('uploading')
    expect(element.querySelector('[role="progressbar"]')?.getAttribute('aria-label')).toBe(
      videoMessages.uploading,
    )
    upload.resolve({ status: 'uploaded', media: 'm1', video: progress('m1', { status: 'pending' }) })
    await done

    expect(element.dataset.state).toBe('processing')
    expect(element.getAttribute('aria-busy')).toBe('true')
    expect(status(element).textContent).toContain('Обработка видео: 0 %')
    expect(dispatchChange).toHaveBeenCalledOnce()
    expect(instance.save()).toEqual({ media: 'm1', caption: '' })

    emit(progress('other', { progress: 90 }))
    expect(status(element).textContent).toContain('Обработка видео: 0 %')
    emit(progress('m1', { progress: 42 }))
    expect(element.querySelector('[data-testid="video-progress"]')?.textContent).toBe('Обработка видео: 42 %')
    expect(element.querySelector<HTMLProgressElement>('progress')!.value).toBe(42)

    emit(
      progress('m1', {
        status: 'ready',
        progress: 100,
        poster: 'http://api/p.jpg',
        width: 1280,
        height: 720,
      }),
    )
    expect(element.dataset.state).toBe('ready')
    const poster = element.querySelector<HTMLImageElement>('[data-testid="video-poster"]')!
    expect(poster.src).toBe('http://api/p.jpg')
    expect(poster.hidden).toBe(false)
    expect(poster.width).toBe(1280)
    expect(status(element).hidden).toBe(true)

    // A late event of the processing does not take the poster back.
    emit(progress('m1', { progress: 99 }))
    expect(element.dataset.state).toBe('ready')
  })

  it('shows the reason of a failed processing, leaves the video out of the document and retries the same file', async () => {
    const upload = vi.fn(async (): Promise<VideoUpload> => ({
      status: 'uploaded',
      media: 'm1',
      video: progress('m1'),
    }))
    const { instance, element, emit, dispatchChange, remove } = tool({ upload })
    await instance.uploadFile(file())

    emit(progress('m1', { status: 'failed', failure: 'video_processing_failed' }))
    expect(element.dataset.state).toBe('error')
    expect(status(element).getAttribute('role')).toBe('alert')
    expect(status(element).textContent).toBe(videoMessages.video_processing_failed)
    expect(buttons(element)).toEqual(['video-retry', 'video-replace', 'video-remove'])
    expect(instance.save().media).toBe('')
    expect(dispatchChange).toHaveBeenCalledTimes(2)

    element.querySelector<HTMLButtonElement>('[data-testid="video-remove"]')!.click()
    expect(remove).toHaveBeenCalledWith(3)

    element.querySelector<HTMLButtonElement>('[data-testid="video-retry"]')!.click()
    await flush()
    expect(upload).toHaveBeenCalledTimes(2)
    expect(element.dataset.state).toBe('processing')
    expect(instance.save().media).toBe('m1')
  })

  it.each([
    ['video_unreadable', videoMessages.video_unreadable],
    ['video_too_long', videoMessages.video_too_long],
  ])(
    'a failure %s is shown with its reason and can only be replaced or removed',
    async (failure, message) => {
      const { instance, element, emit } = tool()
      await instance.uploadFile(file())
      emit(progress('m-clip.mp4', { status: 'failed', failure }))
      expect(status(element).textContent).toBe(message)
      expect(buttons(element)).toEqual(['video-replace', 'video-remove'])
    },
  )

  it.each([
    ['unsupported', videoMessages.unsupported, ['video-replace', 'video-remove']],
    ['too-large', videoMessages['too-large'], ['video-replace', 'video-remove']],
    ['error', videoMessages.error, ['video-retry', 'video-replace', 'video-remove']],
  ] as const)('a refused upload (%s) says why', async (outcome, message, actions) => {
    const { instance, element } = tool({ upload: async () => ({ status: outcome }) })
    await instance.uploadFile(file())
    expect(element.dataset.state).toBe('error')
    expect(status(element).textContent).toBe(message)
    expect(buttons(element)).toEqual(actions)
    expect(instance.save().media).toBe('')
  })

  it('a block drawn with a video asks the server, and asks again after a reconnect', async () => {
    const state = vi
      .fn<VideoConfig['state']>()
      .mockResolvedValueOnce(progress('m7', { progress: 30 }))
      .mockResolvedValueOnce(progress('m7', { status: 'ready', progress: 100, poster: '/p.jpg' }))
    const { instance, element, reconnect, stop } = tool({ state }, { media: 'm7', caption: 'Закат' })
    expect(element.dataset.state).toBe('processing')
    await flush()
    expect(status(element).textContent).toContain('Обработка видео: 30 %')

    reconnect()
    await flush()
    expect(state).toHaveBeenCalledTimes(2)
    expect(element.dataset.state).toBe('ready')
    expect(instance.save()).toEqual({ media: 'm7', caption: 'Закат' })

    // Over: no more questions.
    reconnect()
    await flush()
    expect(state).toHaveBeenCalledTimes(2)

    instance.destroy()
    expect(stop).toHaveBeenCalledOnce()
  })

  it('a video whose state cannot be read is kept and says so', async () => {
    const { instance, element } = tool({ state: async () => null }, { media: 'm-unknown' })
    await flush()
    expect(element.dataset.state).toBe('error')
    expect(status(element).textContent).toBe(videoMessages.unknown)
    expect(instance.save().media).toBe('m-unknown')
  })
})

// #629: the last event may be lost without a break in the channel, so the block also asks the server itself.
describe('the processing without its last event', () => {
  const { first, longest } = silenceBeforeAsking
  const ready = progress('m1', { status: 'ready', progress: 100, poster: 'http://api/p.jpg' })
  const upload = async (): Promise<VideoUpload> => ({
    status: 'uploaded',
    media: 'm1',
    video: progress('m1', { status: 'pending' }),
  })
  const pass = (ms: number) => vi.advanceTimersByTimeAsync(ms)

  beforeEach(() => vi.useFakeTimers())
  afterEach(() => vi.useRealTimers())

  it('a video processed before the answer to the upload is shown ready at once', async () => {
    const state = vi.fn(async () => ready)
    const { instance, element } = tool({ upload, state })
    await instance.uploadFile(file())
    await pass(0)
    expect(element.dataset.state).toBe('ready')
    expect(element.querySelector<HTMLImageElement>('[data-testid="video-poster"]')!.src).toBe(
      'http://api/p.jpg',
    )

    await pass(10 * longest)
    expect(state).toHaveBeenCalledOnce()
  })

  it.each([
    ['ready', ready, 'ready', ''],
    [
      'failed',
      progress('m1', { status: 'failed', failure: 'video_too_long' }),
      'error',
      videoMessages.video_too_long,
    ],
  ] as const)('finds out by itself that the video is %s', async (_, last, shown, message) => {
    let now = progress('m1')
    const state = vi.fn(async () => now)
    const { instance, element, emit } = tool({ upload, state })
    await instance.uploadFile(file())
    await pass(0)
    emit(progress('m1', { progress: 99 }))

    now = last
    await pass(first - 1)
    expect(status(element).textContent).toContain('Обработка видео: 99 %')
    await pass(1)
    expect(element.dataset.state).toBe(shown)
    expect(status(element).textContent).toBe(message)

    await pass(10 * longest)
    expect(state).toHaveBeenCalledTimes(2)
  })

  it('does not ask while events come, then asks ever more rarely and survives a failed question', async () => {
    const state = vi.fn<VideoConfig['state']>().mockRejectedValue(new Error('offline'))
    const { instance, element, emit } = tool({ upload, state })
    await instance.uploadFile(file())
    for (let percent = 1; percent <= 10; percent++) {
      await pass(first - 1)
      emit(progress('m1', { progress: percent }))
    }
    expect(state).toHaveBeenCalledTimes(1)

    const asked: number[] = []
    const start = Date.now()
    state.mockImplementation(async () => {
      asked.push(Date.now() - start)
      return null
    })
    await pass(first + 2 * first + 2 * longest)
    expect(asked).toEqual([first, 3 * first, 3 * first + longest, 3 * first + 2 * longest])
    expect(status(element).textContent).toContain('Обработка видео: 10 %')

    // An event brings the short wait back.
    emit(progress('m1', { progress: 11 }))
    await pass(first)
    expect(asked).toHaveLength(5)
  })

  it('an answer behind an event that came meanwhile does not take the progress back', async () => {
    const answer = deferred<VideoProgress | null>()
    const { instance, element, emit } = tool({ upload, state: () => answer.promise })
    await instance.uploadFile(file())
    emit(progress('m1', { progress: 40 }))
    answer.resolve(progress('m1', { progress: 30 }))
    await pass(0)
    expect(status(element).textContent).toContain('Обработка видео: 40 %')
  })

  it('stops asking when the block is gone, also when it goes during the upload or a question', async () => {
    const state = vi.fn<VideoConfig['state']>(async () => progress('m1'))
    const waiting = tool({ upload, state })
    await waiting.instance.uploadFile(file())
    await pass(0)
    expect(state).toHaveBeenCalledTimes(1)
    waiting.instance.destroy()
    expect(vi.getTimerCount()).toBe(0)

    const asking = tool({ upload, state })
    await asking.instance.uploadFile(file())
    asking.instance.destroy()
    await pass(0)
    expect(vi.getTimerCount()).toBe(0)

    const answer = deferred<VideoUpload>()
    const uploading = tool({ upload: () => answer.promise, state })
    const done = uploading.instance.uploadFile(file())
    uploading.instance.destroy()
    answer.resolve(await upload())
    await done
    expect(uploading.listeners).toHaveLength(0)
    expect(vi.getTimerCount()).toBe(0)
    expect(state).toHaveBeenCalledTimes(2)
  })
})

describe('the video block in the document', () => {
  it('keeps a video with its caption and leaves out one without a file', () => {
    const document = toPostDocument({
      blocks: [
        { id: 'a', type: 'video', data: { media: 'm1', caption: 'Ролик <b>о море</b>' } },
        { id: 'b', type: 'video', data: { media: '', caption: 'x' } },
      ],
    })
    expect(document.blocks).toEqual([
      { id: 'a', type: 'video', data: { media: 'm1', caption: 'Ролик <b>о море</b>' } },
    ])
    expect(isEmptyDocument(document)).toBe(false)
  })
})

describe('the processing from the API', () => {
  const state: VideoState = {
    mediaId: 'm1',
    status: 'ready',
    progress: 100,
    failure: null,
    width: 1920,
    height: 1080,
    durationSeconds: 12.5,
    qualities: ['360p', '720p', '1080p'],
    playlistUrl: '/api/v1/media/m1/video/master.m3u8',
    posterUrl: '/api/v1/media/m1/video/poster.jpg',
  }

  it('makes the poster a link from the API origin', () => {
    expect(videoProgressOf(state, 'http://api.test')).toEqual({
      media: 'm1',
      status: 'ready',
      progress: 100,
      failure: null,
      poster: 'http://api.test/api/v1/media/m1/video/poster.jpg',
      width: 1920,
      height: 1080,
    })
    expect(videoProgressOf({ ...state, status: 'pending', posterUrl: null }, '').poster).toBeNull()
  })

  it('reads only the data of a video event', () => {
    expect(isVideoState(state)).toBe(true)
    expect(isVideoState(null)).toBe(false)
    expect(isVideoState({ mediaId: 'm1' })).toBe(false)
  })
})

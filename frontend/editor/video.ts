// The «Видео» block of the editor (E06-14, ADR-0136): one uploaded video and its caption. The block names the file by
// the id the media service gave (`media`); the server makes the qualities and the poster after the upload (ADR-0135)
// and tells the author's open tabs how far it is in the realtime event `media.video`. States, on the figure as
// data-state: `empty` (a button that opens the file picker; the picker opens by itself when the block is added from
// the menu), `uploading` (an indicator), `processing` («Обработка видео: N %» with a progress bar), `ready` (the
// poster) and `error` (the reason of a failed upload or of failed processing, with «Повторить» when the same file can
// be sent again, «Заменить» and «Удалить»). The progress comes from the event; right after the upload, after a break in
// the realtime channel, and when a block with a video is drawn again (a draft opened, undo), the block asks the server
// where the processing is, and it asks rarely while the processing goes on without events: the last one may be lost.
// A block without an uploaded file, or with a video whose processing failed, is left out of the saved document
// (document.ts). The player is a task of its own (#128): the editor and the post page show the poster.
import type { API, BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import { t } from '../i18n'
import { captionHtmlOf, limitCaption } from './image'

export interface VideoData {
  media: string
  caption: string
}

/** Where the processing of a video is (the API's VideoState, with the poster as a link the browser opens). */
export interface VideoProgress {
  media: string
  status: 'pending' | 'processing' | 'ready' | 'failed'
  /** From 0 to 100; 100 only once ready. */
  progress: number
  /** `video_unreadable`, `video_too_long` or `video_processing_failed` once failed; otherwise null. */
  failure: string | null
  /** The poster once ready; otherwise null. */
  poster: string | null
  width: number | null
  height: number | null
}

/** What uploading a video gave: the file's id and its processing, or why it failed (api/media.ts MediaUpload). */
export type VideoUpload =
  | { status: 'uploaded'; media: string; video: VideoProgress | null }
  | { status: 'unsupported' | 'too-large' | 'unauthorized' | 'error' }

export interface VideoToolConfig {
  upload: (file: File) => Promise<VideoUpload>
  /** The processing of the own video `media` as the server has it now, or null when it cannot be read. */
  state: (media: string) => Promise<VideoProgress | null>
  /**
   * Listens to the processing of the own videos (`media.video` of the account's topic) and to the reconnects of the
   * realtime channel, after which the events of the break are lost. Returns the function that stops listening.
   */
  follow: (onProgress: (progress: VideoProgress) => void, onReconnect: () => void) => () => void
}

export const videoMessages = {
  choose: t('editor.videoChoose'),
  replace: t('editor.videoReplace'),
  remove: t('editor.videoRemove'),
  retry: t('common.retry'),
  uploading: t('editor.videoUploading'),
  processing: t('editor.videoProcessing'),
  caption: t('editor.imageCaption'),
  unknown: t('editor.videoUnknown'),
  unsupported: t('editor.videoUnsupported'),
  'too-large': t('editor.videoTooLarge'),
  unauthorized: t('editor.videoUnauthorized'),
  error: t('editor.videoFailed'),
  video_unreadable: t('editor.videoUnreadable'),
  video_too_long: t('editor.videoTooLong'),
  video_processing_failed: t('editor.videoProcessingFailed'),
} as const

/** «Обработка видео: N %». */
export function processingText(progress: number): string {
  return t('editor.videoProcessingPercent', { percent: Math.min(Math.max(Math.round(progress), 0), 100) })
}

/** The reason of a failed processing as the author reads it. */
export function failureText(failure: string | null): string {
  return failure === 'video_unreadable' || failure === 'video_too_long'
    ? videoMessages[failure]
    : videoMessages.video_processing_failed
}

const videoIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="2" y="5" width="14" height="14" rx="2"/><path d="m16 10 6-4v12l-6-4"/></svg>'

/** The file types the picker offers: the formats the media service takes for a video (FR-MEDIA). */
export const videoAccept = 'video/mp4,video/quicktime,video/webm,.mp4,.mov,.webm'

// The last known processing of the videos of this page, by file id: undo, redo and a block drawn again show it at once
// and then ask the server.
const known = new Map<string, VideoProgress>()

/**
 * How long a video being processed waits for an event before the block asks the server itself; each question without
 * an event in between doubles the wait, up to the longest one.
 */
export const silenceBeforeAsking = { first: 30_000, longest: 120_000 } as const

const isOver = (progress: VideoProgress | null) =>
  progress?.status === 'ready' || progress?.status === 'failed'

type State = 'empty' | 'uploading' | 'processing' | 'ready' | 'error'

export class VideoTool implements BlockTool {
  static get toolbox(): ToolboxConfig {
    return { title: 'Video', icon: videoIcon }
  }

  // Enter in the caption goes on with a text block; Editor.js must not split the block on it.
  static get enableLineBreaks() {
    return true
  }

  static get isReadOnlySupported() {
    return true
  }

  private readonly api: API
  private readonly block: BlockAPI | undefined
  private readonly config: VideoToolConfig
  private readonly element: HTMLElement
  private readonly poster: HTMLImageElement
  private readonly status: HTMLElement
  private readonly actions: HTMLElement
  private readonly caption: HTMLElement
  private readonly input: HTMLInputElement
  private media: string | null = null
  private progress: VideoProgress | null = null
  private file: File | null = null
  private started = false
  private stop: (() => void) | null = null
  private timer: ReturnType<typeof setTimeout> | undefined
  /** How many events of this video came: an answer asked for before the latest one is behind it. */
  private events = 0
  private destroyed = false

  constructor({
    data,
    api,
    block,
    config,
    readOnly,
  }: BlockToolConstructorOptions<Partial<VideoData>, VideoToolConfig>) {
    this.api = api
    this.block = block
    this.config = config ?? {
      upload: async () => ({ status: 'error' }),
      state: async () => null,
      follow: () => () => undefined,
    }
    this.element = document.createElement('figure')
    this.element.classList.add('ce-video')
    this.element.dataset.testid = 'video-block'
    this.element.contentEditable = 'false'

    this.poster = document.createElement('img')
    this.poster.classList.add('ce-video__poster')
    this.poster.alt = ''
    this.poster.dataset.testid = 'video-poster'
    this.status = document.createElement('div')
    this.status.classList.add('ce-video__status')
    this.actions = document.createElement('div')
    this.actions.classList.add('ce-video__actions')
    this.input = document.createElement('input')
    this.input.type = 'file'
    this.input.accept = videoAccept
    this.input.hidden = true
    this.input.dataset.testid = 'video-input'
    this.input.addEventListener('change', () => {
      const file = this.input.files?.[0]
      this.input.value = ''
      if (file) void this.uploadFile(file)
    })

    this.caption = document.createElement('figcaption')
    this.caption.classList.add('ce-video__caption')
    this.caption.dataset.placeholder = videoMessages.caption
    this.caption.contentEditable = readOnly ? 'false' : 'true'
    this.caption.dir = 'auto'
    this.caption.innerHTML = typeof data?.caption === 'string' ? data.caption : ''
    if (!readOnly) {
      limitCaption(this.caption)
      this.caption.addEventListener('keydown', (event) => this.onCaptionKeydown(event))
    }

    this.element.append(this.poster, this.status, this.actions, this.input, this.caption)
    if (typeof data?.media === 'string' && data.media) {
      this.media = data.media
      this.started = true
      const last = known.get(data.media)
      if (last) this.apply(last)
      else this.show('processing')
      this.listen()
      void this.refresh()
    } else this.show('empty')
  }

  render(): HTMLElement {
    return this.element
  }

  /** Added from the block menu: the file picker opens at once. */
  rendered() {
    setTimeout(() => {
      if (!this.started && !this.media && this.element.isConnected) this.input.click()
    }, 0)
  }

  save(): VideoData {
    return {
      media: this.media && this.progress?.status !== 'failed' ? this.media : '',
      caption: captionHtmlOf(this.caption),
    }
  }

  // A block on its way or failed is kept like an empty paragraph; document.ts leaves it out of the saved document.
  validate(): boolean {
    return true
  }

  destroy() {
    this.destroyed = true
    clearTimeout(this.timer)
    this.stop?.()
    this.stop = null
  }

  /** Uploads `file` into the block; called by the file picker. */
  async uploadFile(file: File): Promise<void> {
    clearTimeout(this.timer)
    this.started = true
    this.file = file
    this.media = null
    this.progress = null
    this.show('uploading')
    const outcome = await this.config.upload(file).catch((): VideoUpload => ({ status: 'error' }))
    if (this.destroyed || this.file !== file) return
    if (outcome.status !== 'uploaded') return this.show('error', videoMessages[outcome.status])
    this.media = outcome.media
    this.listen()
    this.apply(outcome.video ?? { ...pending, media: outcome.media })
    this.block?.dispatchChange()
    // The events sent before the answer named the file are missed, and a short video may be ready by now.
    void this.refresh()
  }

  private listen() {
    if (this.stop) return
    this.stop = this.config.follow(
      (progress) => {
        if (progress.media !== this.media) return
        this.events++
        this.apply(progress)
        this.askAfter(silenceBeforeAsking.first)
      },
      () => void this.refresh(),
    )
  }

  /** Asks the server after `wait` without an event, unless the processing is over. */
  private askAfter(wait: number) {
    clearTimeout(this.timer)
    if (this.destroyed || isOver(this.progress)) return
    this.timer = setTimeout(() => void this.refresh(Math.min(wait * 2, silenceBeforeAsking.longest)), wait)
  }

  /** Asks the server where the processing is, unless it is over; asks again after `wait` without an event. */
  private async refresh(wait: number = silenceBeforeAsking.first) {
    const media = this.media
    if (this.destroyed || !media || isOver(this.progress)) return
    this.askAfter(wait)
    const events = this.events
    const progress = await this.config.state(media).catch(() => null)
    if (this.destroyed || media !== this.media) return
    if (progress) {
      if (events === this.events || isOver(progress)) this.apply(progress)
    } else if (!this.progress) {
      clearTimeout(this.timer)
      this.show('error', videoMessages.unknown)
    }
  }

  private apply(progress: VideoProgress) {
    const before = this.progress
    // A late event (or one the poll already passed) does not take a ready or failed video back to processing.
    if (isOver(before) && !isOver(progress)) return
    this.progress = progress
    if (isOver(progress)) clearTimeout(this.timer)
    known.set(progress.media, progress)
    if (progress.status === 'ready') this.show('ready')
    else if (progress.status === 'failed') this.show('error', failureText(progress.failure))
    else this.show('processing')
    if (before?.status !== progress.status && (progress.status === 'failed' || before?.status === 'failed'))
      this.block?.dispatchChange()
  }

  private show(state: State, message = '') {
    this.element.dataset.state = state
    this.element.setAttribute('aria-busy', state === 'uploading' || state === 'processing' ? 'true' : 'false')
    const progress = this.progress
    if (state === 'ready' && progress?.poster) {
      this.poster.src = progress.poster
      if (progress.width && progress.height) {
        this.poster.width = progress.width
        this.poster.height = progress.height
        this.poster.style.aspectRatio = `${progress.width} / ${progress.height}`
      }
    } else this.poster.removeAttribute('src')
    this.poster.hidden = state !== 'ready'

    this.status.replaceChildren()
    this.status.removeAttribute('role')
    if (state === 'uploading') {
      const indicator = document.createElement('span')
      indicator.classList.add('ce-image__spinner')
      indicator.setAttribute('role', 'progressbar')
      indicator.setAttribute('aria-label', videoMessages.uploading)
      this.status.append(indicator, videoMessages.uploading)
    } else if (state === 'processing') {
      const percent = progress?.progress ?? 0
      const text = document.createElement('span')
      text.dataset.testid = 'video-progress'
      text.textContent = processingText(percent)
      const bar = document.createElement('progress')
      bar.classList.add('ce-video__bar')
      bar.max = 100
      bar.value = percent
      bar.setAttribute('aria-label', videoMessages.processing)
      this.status.append(text, bar)
    } else if (state === 'error') {
      this.status.setAttribute('role', 'alert')
      this.status.textContent = message
    }
    this.status.hidden = state === 'ready' || state === 'empty'

    this.actions.replaceChildren()
    if (state === 'empty')
      this.actions.append(this.button(videoMessages.choose, 'video-choose', () => this.pick()))
    if (state === 'error') {
      const file = this.file
      const again = progress
        ? progress.failure === 'video_processing_failed'
        : message !== videoMessages.unknown
      if (file && again && message !== videoMessages.unsupported && message !== videoMessages['too-large'])
        this.actions.append(this.button(videoMessages.retry, 'video-retry', () => void this.uploadFile(file)))
      this.actions.append(
        this.button(videoMessages.replace, 'video-replace', () => this.pick()),
        this.button(videoMessages.remove, 'video-remove', () => this.remove()),
      )
    }
    this.actions.hidden = this.actions.childElementCount === 0
    this.caption.hidden = state === 'empty'
  }

  private button(label: string, testid: string, onClick: () => void): HTMLButtonElement {
    const button = document.createElement('button')
    button.type = 'button'
    button.classList.add('ce-image__button')
    button.dataset.testid = testid
    button.textContent = label
    button.addEventListener('click', onClick)
    return button
  }

  private pick() {
    this.started = true
    this.input.click()
  }

  private remove() {
    const index = this.block ? this.api.blocks.getBlockIndex(this.block.id) : -1
    if (index >= 0) this.api.blocks.delete(index)
  }

  // The caption is one line: Enter goes on with a text block after the video.
  private onCaptionKeydown(event: KeyboardEvent) {
    if (event.key !== 'Enter' || event.isComposing) return
    event.preventDefault()
    event.stopPropagation()
    const index = this.block
      ? this.api.blocks.getBlockIndex(this.block.id)
      : this.api.blocks.getCurrentBlockIndex()
    if (index < 0) return
    this.api.blocks.insert('paragraph', { text: '' }, undefined, index + 1, true)
    this.api.caret.setToBlock(index + 1, 'start')
  }
}

const pending: Omit<VideoProgress, 'media'> = {
  status: 'pending',
  progress: 0,
  failure: null,
  poster: null,
  width: null,
  height: null,
}

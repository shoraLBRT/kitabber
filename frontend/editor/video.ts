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
// (document.ts). The upload and the processing are followed by video-processing.ts, shared with the quick post. The
// player is a task of its own (#128): the editor and the post page show the poster.
import type { API, BlockAPI, BlockTool, BlockToolConstructorOptions, ToolboxConfig } from '@editorjs/editorjs'
import { captionHtmlOf, limitCaption } from './image'
import { videoAccept } from './media-kinds'
import {
  VideoProcessing,
  processingText,
  videoMessages,
  type VideoConfig,
  type VideoStage,
} from './video-processing'

export interface VideoData {
  media: string
  caption: string
}

const videoIcon =
  '<svg xmlns="http://www.w3.org/2000/svg" width="20" height="20" viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linecap="round" stroke-linejoin="round" aria-hidden="true"><rect x="2" y="5" width="14" height="14" rx="2"/><path d="m16 10 6-4v12l-6-4"/></svg>'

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
  private readonly video: VideoProcessing
  private readonly element: HTMLElement
  private readonly poster: HTMLImageElement
  private readonly status: HTMLElement
  private readonly actions: HTMLElement
  private readonly caption: HTMLElement
  private readonly input: HTMLInputElement
  private started = false

  constructor({
    data,
    api,
    block,
    config,
    readOnly,
  }: BlockToolConstructorOptions<Partial<VideoData>, VideoConfig>) {
    this.api = api
    this.block = block
    this.video = new VideoProcessing(
      config ?? {
        upload: async () => ({ status: 'error' }),
        state: async () => null,
        follow: () => () => undefined,
      },
      {
        show: (stage, message) => this.show(stage, message),
        changed: () => this.block?.dispatchChange(),
      },
    )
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
      this.started = true
      this.video.resume(data.media)
    } else this.show('empty')
  }

  render(): HTMLElement {
    return this.element
  }

  /** Added from the block menu: the file picker opens at once. */
  rendered() {
    setTimeout(() => {
      if (!this.started && !this.video.media && this.element.isConnected) this.input.click()
    }, 0)
  }

  save(): VideoData {
    return {
      media: this.video.saved ?? '',
      caption: captionHtmlOf(this.caption),
    }
  }

  // A block on its way or failed is kept like an empty paragraph; document.ts leaves it out of the saved document.
  validate(): boolean {
    return true
  }

  destroy() {
    this.video.destroy()
  }

  /** Uploads `file` into the block; called by the file picker. */
  async uploadFile(file: File): Promise<void> {
    this.started = true
    await this.video.upload(file)
  }

  private show(state: VideoStage, message = '') {
    this.element.dataset.state = state
    this.element.setAttribute('aria-busy', state === 'uploading' || state === 'processing' ? 'true' : 'false')
    const progress = this.video.progress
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
      if (this.video.canRetry)
        this.actions.append(this.button(videoMessages.retry, 'video-retry', () => void this.video.retry()))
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

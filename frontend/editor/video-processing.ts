// An uploaded video on its way to a ready one (ADR-0136), the same for the «Видео» block of the full editor (video.ts)
// and for the quick post above the feed (QuickPostForm.vue, ADR-0055): the upload, the processing from the realtime
// event `media.video`, the poster once ready, and the reason of a failure. Right after the upload, after a break in the
// realtime channel, and for a video that was uploaded before, it asks the server where the processing is, and it asks
// rarely while the processing goes on without events: the last one may be lost. It draws nothing: the owner gets every
// change of the stage. The quick post loads this module only when a video is attached.
import { t } from '../i18n'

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

export interface VideoConfig {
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

export type VideoStage = 'empty' | 'uploading' | 'processing' | 'ready' | 'error'

export interface VideoOwner {
  /** Shows the stage; `message` is the reason of an `error`. */
  show: (stage: VideoStage, message: string) => void
  /** The video came into the document or left it. */
  changed?: () => void
}

export class VideoProcessing {
  media: string | null = null
  progress: VideoProgress | null = null
  private file: File | null = null
  private message = ''
  private stop: (() => void) | null = null
  private timer: ReturnType<typeof setTimeout> | undefined
  /** How many events of this video came: an answer asked for before the latest one is behind it. */
  private events = 0
  private destroyed = false

  constructor(
    private readonly config: VideoConfig,
    private readonly owner: VideoOwner,
  ) {}

  /** The file the document names: none while the upload is on its way and once the processing failed. */
  get saved(): string | null {
    return this.progress?.status === 'failed' ? null : this.media
  }

  /** Whether sending the same file again may help after the `error` shown. */
  get canRetry(): boolean {
    if (!this.file) return false
    if (this.progress) return this.progress.failure === 'video_processing_failed'
    return (
      this.message !== videoMessages.unknown &&
      this.message !== videoMessages.unsupported &&
      this.message !== videoMessages['too-large']
    )
  }

  /** Follows a video uploaded before. */
  resume(media: string) {
    this.media = media
    const last = known.get(media)
    if (last) this.apply(last)
    else this.show('processing')
    this.listen()
    void this.refresh()
  }

  async upload(file: File): Promise<void> {
    clearTimeout(this.timer)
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
    this.owner.changed?.()
    // The events sent before the answer named the file are missed, and a short video may be ready by now.
    void this.refresh()
  }

  /** Uploads the same file again. */
  async retry(): Promise<void> {
    if (this.file) await this.upload(this.file)
  }

  destroy() {
    this.destroyed = true
    clearTimeout(this.timer)
    this.stop?.()
    this.stop = null
  }

  private show(stage: VideoStage, message = '') {
    this.message = message
    this.owner.show(stage, message)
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
      this.owner.changed?.()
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

// Uploading a file through the media service (E06-01, ADR-0030), here for the avatar (E04-03, ADR-0034), the pictures
// of a post (E05-06) and its videos (E06-14, ADR-0136). The API checks the type by content and the size; the outcome is
// what the form tells the person.
import type { ApiClient, components } from './client'
import type { VideoProgress } from '../editor/video-processing'
import type { ImageLoop } from '../types/ui'

export type UploadedMedia = components['schemas']['UploadedMedia']

export type MediaUpload =
  | { status: 'uploaded'; media: UploadedMedia }
  | { status: 'unsupported' }
  | { status: 'too-large' }
  | { status: 'unauthorized' }
  | { status: 'error' }

/** POST /media with the file in the field `file` (multipart/form-data). */
export async function uploadMedia(client: ApiClient, file: Blob, fileName: string): Promise<MediaUpload> {
  try {
    const form = new FormData()
    // A File carries its name everywhere; some FormData implementations drop the name given next to a Blob.
    form.append('file', new File([file], fileName, { type: file.type }))
    const { data, response } = await client.POST('/api/v1/media', {
      // The generated type describes the form's fields; the body sent is the ready FormData itself.
      body: form as never,
      bodySerializer: (body) => body as unknown as FormData,
    })
    return mediaUploadOutcome(response.status, data)
  } catch {
    return { status: 'error' }
  }
}

/** The outcome of POST /media from the answer's status and, when the file was taken, the uploaded file. */
export function mediaUploadOutcome(status: number, media: UploadedMedia | undefined): MediaUpload {
  if (media) return { status: 'uploaded', media }
  if (status === 415) return { status: 'unsupported' }
  if (status === 413) return { status: 'too-large' }
  if (status === 401) return { status: 'unauthorized' }
  return { status: 'error' }
}

/** An uploaded audio file for the player: GET /api/v1/media/{id}/audio, public, in byte ranges (E05-18, ADR-0158). */
export function audioPath(media: string): string {
  return `/api/v1/media/${encodeURIComponent(media)}/audio`
}

/** An attached file as a download under its original name: GET /api/v1/media/{id}/file, public (E05-18, ADR-0158). */
export function filePath(media: string): string {
  return `/api/v1/media/${encodeURIComponent(media)}/file`
}

/**
 * The looping video of an animated GIF as the page plays it (E06-08, ADR-0164): the API's paths made links the browser
 * opens from `apiBase`; `null` without a ready video.
 */
export function imageLoopOf(
  loop: components['schemas']['ImageLoop'] | null | undefined,
  apiBase: string,
): ImageLoop | null {
  if (!loop) return null
  return { mp4: apiBase + loop.mp4Url, webm: loop.webmUrl ? apiBase + loop.webmUrl : null }
}

export type VideoState = components['schemas']['VideoState']

/** The poster of a ready video (E06-14, ADR-0136): GET /api/v1/media/{id}/video/poster.jpg, public (ADR-0135). */
export function videoPosterPath(media: string): string {
  return `/api/v1/media/${encodeURIComponent(media)}/video/poster.jpg`
}

/** The master playlist of a ready video (E06-07, ADR-0137): the one address the player opens, public (ADR-0135). */
export function videoMasterPath(media: string): string {
  return `/api/v1/media/${encodeURIComponent(media)}/video/master.m3u8`
}

/**
 * Reads a video's master playlist from its full address (public, no token): the text, or `processing` while the
 * video is not ready (404), or `failed` (ADR-0137). It is a file, not a call of the generated client.
 */
export async function readVideoMaster(url: string): Promise<string | 'processing' | 'failed'> {
  try {
    const response = await fetch(url)
    if (response.status === 404) return 'processing'
    return response.ok ? await response.text() : 'failed'
  } catch {
    return 'failed'
  }
}

/** The realtime event of the own account's topic: the processing of one of the person's videos moved (ADR-0135). */
export const videoEventType = 'media.video'

/**
 * The processing of a video for the editor's «Видео» block (E06-14, ADR-0136): the API's state, with the poster's API
 * path made a link the browser opens from `apiBase` (public.apiBase, '' behind the stand's proxy).
 */
export function videoProgressOf(state: VideoState, apiBase: string): VideoProgress {
  const status = (['pending', 'processing', 'ready', 'failed'] as const).find(
    (known) => known === state.status,
  )
  return {
    media: state.mediaId,
    status: status ?? 'processing',
    progress: state.progress,
    failure: state.failure,
    poster: state.posterUrl ? `${apiBase}${state.posterUrl}` : null,
    width: state.width,
    height: state.height,
  }
}

/** True for the data of a `media.video` event that reads as a VideoState. */
export function isVideoState(data: unknown): data is VideoState {
  const state = data as Partial<VideoState> | null
  return (
    typeof state?.mediaId === 'string' &&
    typeof state.status === 'string' &&
    typeof state.progress === 'number'
  )
}

/** GET /media/{id}/video: the processing of the caller's own video; `null` when it is not theirs or cannot be read. */
export async function loadVideoState(client: ApiClient, mediaId: string): Promise<VideoState | null> {
  try {
    const { data } = await client.GET('/api/v1/media/{id}/video', { params: { path: { id: mediaId } } })
    return data ?? null
  } catch {
    return null
  }
}

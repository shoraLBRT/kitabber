// The attachments of a comment form (E09-10, ADR-0139): up to four pictures (a GIF is a picture) or one video, never
// both — the same limits the server checks (CommentAttachments). A file goes up through the site's server as soon as it
// is picked (server/routes/bff/media.post.ts, bff/video.post.ts); the form sends only the uploaded files' ids, with a
// picture's size as the browser measured it, so the tree holds its place before it loads.
import type { CommentAttachment, CommentAttachmentInput } from '../api/comments'
import type { MediaUpload } from '../api/media'
import { t } from '../i18n'

/** The most pictures a comment takes (CommentAttachments.MaxImages). */
export const maxCommentImages = 4

export type AttachmentKind = 'image' | 'video'

/** An attachment of the form: being uploaded, uploaded (`media`), or failed with the reason. */
export type CommentAttachmentDraft = {
  key: string
  kind: AttachmentKind
  /** The picked file as the browser shows it (an object URL); empty for a video. */
  preview: string
  status: 'uploading' | 'ready' | 'error'
  media?: string
  width?: number
  height?: number
  message?: string
}

/** What uploading a file of an attachment gave. */
export type AttachmentUpload =
  { status: 'uploaded'; media: string } | { status: 'unsupported' | 'too-large' | 'unauthorized' | 'error' }

/** Which kinds the form may still take next to `drafts`: pictures up to the limit, a video only alone. */
export function attachable(drafts: readonly CommentAttachmentDraft[]): Record<AttachmentKind, boolean> {
  const images = drafts.filter((draft) => draft.kind === 'image').length
  const videos = drafts.length - images
  return { image: videos === 0 && images < maxCommentImages, video: drafts.length === 0 }
}

/** The uploaded attachments in their order, as the server takes them. */
export function attachmentInputs(drafts: readonly CommentAttachmentDraft[]): CommentAttachmentInput[] {
  return drafts.flatMap((draft) =>
    draft.status === 'ready' && draft.media
      ? [
          draft.kind === 'image'
            ? { media: draft.media, width: draft.width, height: draft.height }
            : { media: draft.media },
        ]
      : [],
  )
}

/** The reason a failed upload shows under its attachment. */
export function uploadMessage(kind: AttachmentKind, status: AttachmentUpload['status']): string {
  const image = kind === 'image'
  if (status === 'unsupported') return t(image ? 'editor.imageUnsupported' : 'editor.videoUnsupported')
  if (status === 'too-large') return t(image ? 'editor.imageTooLarge' : 'editor.videoTooLarge')
  if (status === 'unauthorized') return t(image ? 'editor.imageUnauthorized' : 'editor.videoUnauthorized')
  return t(image ? 'editor.imageFailed' : 'editor.videoFailed')
}

/**
 * The picture's size in pixels as the browser decodes the file (the first frame of a GIF), or null when it cannot:
 * the server then keeps 1 by 1 and the tree draws the picture square.
 */
export async function measureImage(file: Blob): Promise<{ width: number; height: number } | null> {
  if (typeof createImageBitmap !== 'function') return null
  try {
    const bitmap = await createImageBitmap(file)
    const size = { width: bitmap.width, height: bitmap.height }
    bitmap.close()
    return size.width > 0 && size.height > 0 ? size : null
  } catch {
    return null
  }
}

/** The attachments of a comment shown before the server keeps it: a picture from the picked file itself. */
export function localAttachments(drafts: readonly CommentAttachmentDraft[]): CommentAttachment[] {
  return drafts.flatMap((draft): CommentAttachment[] =>
    draft.status !== 'ready' || !draft.media
      ? []
      : draft.kind === 'image'
        ? [
            {
              media: draft.media,
              kind: 'image',
              width: draft.width ?? null,
              height: draft.height ?? null,
              sources: draft.preview ? [{ url: draft.preview, width: draft.width ?? 320 }] : [],
              preview: null,
            },
          ]
        : [{ media: draft.media, kind: 'video', width: null, height: null, sources: [], preview: null }],
  )
}

/** Uploads a picked file through the site's server: a picture to bff/media (20 MB), a video to bff/video (500 MB). */
export async function uploadCommentFile(file: File, kind: AttachmentKind): Promise<AttachmentUpload> {
  const form = new FormData()
  form.append('file', file, file.name)
  const request =
    kind === 'image'
      ? $fetch<MediaUpload>('/bff/media', { method: 'POST', body: form })
      : $fetch<MediaUpload>('/bff/video', { method: 'POST', body: form })
  const outcome = await request.catch((): MediaUpload => ({ status: 'error' }))
  return outcome.status === 'uploaded' ? { status: 'uploaded', media: outcome.media.id } : outcome
}

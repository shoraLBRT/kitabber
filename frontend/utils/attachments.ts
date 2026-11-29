// The audio and the attached files of a post (E05-18, ADR-0158): where the browser opens them, how the size of a file
// reads and which icon its type gets. The editor's blocks (editor/attachment.ts) and the post page (PostBlocks.vue)
// draw them alike.
import { t } from '../i18n'

/** An uploaded audio file for the player: GET /api/v1/media/{id}/audio, public, in byte ranges (ADR-0158). */
export function audioPath(media: string): string {
  return `/api/v1/media/${encodeURIComponent(media)}/audio`
}

/** An attached file as a download under its original name: GET /api/v1/media/{id}/file, public (ADR-0158). */
export function filePath(media: string): string {
  return `/api/v1/media/${encodeURIComponent(media)}/file`
}

/** «512 Б», «12,5 КБ», «3,4 МБ»: one decimal from a kilobyte on, a comma as in Russian. */
export function fileSizeText(bytes: number): string {
  const one = (value: number) => (Math.round(value * 10) / 10).toString().replace('.', ',')
  if (bytes < 1024) return t('post.bytes', { size: Math.max(0, Math.round(bytes)) })
  if (bytes < 1024 * 1024) return t('post.kilobytes', { size: one(bytes / 1024) })
  return t('post.megabytes', { size: one(bytes / (1024 * 1024)) })
}

export type FileType = 'pdf' | 'text' | 'document' | 'sheet' | 'slides' | 'book' | 'archive' | 'other'

const typeOfExtension: Record<string, FileType> = {
  pdf: 'pdf',
  txt: 'text',
  docx: 'document',
  odt: 'document',
  xlsx: 'sheet',
  ods: 'sheet',
  pptx: 'slides',
  odp: 'slides',
  epub: 'book',
  zip: 'archive',
  '7z': 'archive',
}

/** The kind of icon a file gets, by its name's extension (the server took the name only with a matching content). */
export function fileTypeOf(name: string): FileType {
  const dot = name.lastIndexOf('.')
  return (dot >= 0 && typeOfExtension[name.slice(dot + 1).toLowerCase()]) || 'other'
}

/** The extension as the icon's label: «PDF», «DOCX»; «ФАЙЛ» without one. */
export function fileLabelOf(name: string): string {
  const dot = name.lastIndexOf('.')
  const extension = dot >= 0 ? name.slice(dot + 1) : ''
  return extension && extension.length <= 5 ? extension.toUpperCase() : t('post.fileUnnamed').toUpperCase()
}

/** The formats the file picker offers: those the media service takes (FR-MEDIA, ADR-0158). */
export const audioAccept =
  'audio/mpeg,audio/mp4,audio/ogg,audio/wav,audio/flac,.mp3,.m4a,.ogg,.oga,.opus,.wav,.flac'

export const fileAccept = '.pdf,.txt,.docx,.xlsx,.pptx,.odt,.ods,.odp,.epub,.zip,.7z'

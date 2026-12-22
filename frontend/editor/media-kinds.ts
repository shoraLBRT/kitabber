// The pictures and the videos the media service takes: what the file pickers offer, and which of the two a picked,
// pasted or dropped file is. Kept apart from the blocks, so the quick post above the feed (ADR-0055) does not load them.

/** The pictures the media service takes (ADR-0030); the «Фото» block says the same in its error. */
const imageTypes = new Set(['image/jpeg', 'image/png', 'image/gif', 'image/webp'])
const imageExtensions = new Set(['jpg', 'jpeg', 'png', 'gif', 'webp'])

/** The videos the media service takes (ADR-0136). */
const videoTypes = new Set(['video/mp4', 'video/quicktime', 'video/webm'])
const videoExtensions = new Set(['mp4', 'mov', 'webm'])

/** The file types a picker of photos offers. */
export const imageAccept = 'image/jpeg,image/png,image/gif,image/webp'

/** The file types a picker of videos offers: the formats the media service takes for a video (FR-MEDIA). */
export const videoAccept = 'video/mp4,video/quicktime,video/webm,.mp4,.mov,.webm'

/** What kind of block takes `file`: by its type, or by its extension when the browser gives none. */
export function kindOf(file: Pick<File, 'name' | 'type'>): 'image' | 'video' | null {
  const type = file.type.toLowerCase()
  if (imageTypes.has(type)) return 'image'
  if (videoTypes.has(type)) return 'video'
  if (type !== '' && type !== 'application/octet-stream') return null
  const extension = file.name.toLowerCase().split('.').pop() ?? ''
  if (imageExtensions.has(extension)) return 'image'
  if (videoExtensions.has(extension)) return 'video'
  return null
}

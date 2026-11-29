// Pasting and dropping files into the editor (E05-11, ADR-0142). A picture becomes a «Фото» block, several pictures in
// a row a «Галерея» block (at most galleryMaxItems: the gallery takes the first ones and says the rest were not added),
// a video a «Видео» block; a mix becomes separate blocks in the order of the files. Any other file is refused with a
// toast and nothing is inserted for it. A paste carrying text as well (a table copied from a spreadsheet brings its
// picture too) stays a text paste, so text and HTML paste work as before. A drop lands between the blocks the pointer
// is over, with the line of the block move (move.ts) showing where; a paste goes after the caret's block. The blocks
// upload as when the file was picked, so the size limits and their messages are the blocks' own.
import { t } from '../i18n'
import { dropAttribute, dropIndex } from './move'

/** The pictures the media service takes (ADR-0030); the «Фото» block says the same in its error. */
const imageTypes = new Set(['image/jpeg', 'image/png', 'image/gif', 'image/webp'])
const imageExtensions = new Set(['jpg', 'jpeg', 'png', 'gif', 'webp'])

/** The videos the media service takes (ADR-0136, video.ts videoAccept). */
const videoTypes = new Set(['video/mp4', 'video/quicktime', 'video/webm'])
const videoExtensions = new Set(['mp4', 'mov', 'webm'])

/** A block to insert for some of the files. */
export type FileBlock =
  { type: 'image'; file: File } | { type: 'gallery'; files: File[] } | { type: 'video'; file: File }

export interface FilePlan {
  blocks: FileBlock[]
  refused: File[]
}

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

/** The blocks for `files` in their order: pictures next to each other share a gallery; the rest is refused. */
export function planFiles(files: readonly File[]): FilePlan {
  const blocks: FileBlock[] = []
  const refused: File[] = []
  let pictures: File[] = []
  const flush = () => {
    if (pictures.length === 1) blocks.push({ type: 'image', file: pictures[0]! })
    else if (pictures.length > 1) blocks.push({ type: 'gallery', files: pictures })
    pictures = []
  }
  for (const file of files) {
    const kind = kindOf(file)
    if (kind === 'image') pictures.push(file)
    else if (kind === 'video') {
      flush()
      blocks.push({ type: 'video', file })
    } else refused.push(file)
  }
  flush()
  return { blocks, refused }
}

/** The toast for refused files, naming them. */
export function refusedMessage(refused: readonly Pick<File, 'name'>[]): string {
  const names = refused.map((file) => file.name || t('editor.filesUnnamed')).join(', ')
  return t('editor.filesRefused', { names })
}

/** The files a paste or a drop carries, or none when it is text: a paste with text in it stays a text paste. */
export function filesOf(data: DataTransfer | null, paste: boolean): File[] {
  if (!data) return []
  const files = Array.from(data.files ?? [])
  if (files.length === 0) return []
  if (paste && data.getData('text/plain').trim() !== '') return []
  return files
}

/** Whether a drag brings files from outside the page (not text or a block moved inside the editor). */
export function dragsFiles(data: DataTransfer | null): boolean {
  return !!data && Array.from(data.types ?? []).includes('Files')
}

export interface FileDropOptions {
  /** The index of the caret's block, or -1 when the caret is outside the editor. */
  current: () => number
  /** Inserts the blocks at `index` (the count of blocks for the end). */
  insert: (blocks: FileBlock[], index: number) => void
  /** Says that some files were refused. */
  refuse: (message: string) => void
}

/**
 * Turns on pasting and dropping files into the editor at holder; returns the function that turns it off. The events are
 * taken before Editor.js sees them (capture on the holder), and only when they carry files.
 */
export function acceptFiles(holder: HTMLElement, options: FileDropOptions): () => void {
  const blocks = () => Array.from(holder.querySelectorAll<HTMLElement>('.ce-block'))
  let marked: HTMLElement | null = null

  const unmark = () => {
    marked?.removeAttribute(dropAttribute)
    marked = null
    delete holder.dataset.fileDrop
  }

  const indexAt = (y: number) => {
    const middles = blocks().map((block) => {
      const box = block.getBoundingClientRect()
      return box.top + box.height / 2
    })
    return dropIndex(middles, -1, y)
  }

  const mark = (index: number) => {
    const all = blocks()
    const target = all[index] ?? all[all.length - 1] ?? null
    const side = index < all.length ? 'before' : 'after'
    if (marked && marked !== target) marked.removeAttribute(dropAttribute)
    marked = target
    target?.setAttribute(dropAttribute, side)
    holder.dataset.fileDrop = 'true'
  }

  const take = (files: File[], index: number) => {
    const plan = planFiles(files)
    if (plan.refused.length > 0) options.refuse(refusedMessage(plan.refused))
    if (plan.blocks.length > 0) options.insert(plan.blocks, index)
  }

  const onPaste = (event: ClipboardEvent) => {
    const files = filesOf(event.clipboardData, true)
    if (files.length === 0) return
    event.preventDefault()
    event.stopPropagation()
    const current = options.current()
    take(files, current < 0 ? blocks().length : current + 1)
  }

  const onDragOver = (event: DragEvent) => {
    if (!dragsFiles(event.dataTransfer)) return
    event.preventDefault()
    event.stopPropagation()
    if (event.dataTransfer) event.dataTransfer.dropEffect = 'copy'
    mark(indexAt(event.clientY))
  }

  const onDragLeave = (event: DragEvent) => {
    const to = event.relatedTarget
    if (to instanceof Node && holder.contains(to)) return
    unmark()
  }

  const onDrop = (event: DragEvent) => {
    const files = filesOf(event.dataTransfer, false)
    unmark()
    if (files.length === 0) return
    event.preventDefault()
    event.stopPropagation()
    take(files, indexAt(event.clientY))
  }

  holder.addEventListener('paste', onPaste, true)
  holder.addEventListener('dragover', onDragOver, true)
  holder.addEventListener('dragleave', onDragLeave, true)
  holder.addEventListener('drop', onDrop, true)
  return () => {
    unmark()
    holder.removeEventListener('paste', onPaste, true)
    holder.removeEventListener('dragover', onDragOver, true)
    holder.removeEventListener('dragleave', onDragLeave, true)
    holder.removeEventListener('drop', onDrop, true)
  }
}

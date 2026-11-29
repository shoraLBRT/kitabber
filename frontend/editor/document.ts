// Post document of the block editor (E05-01, ADR-0026): the format the server checks and stores (ADR-0023),
// `{version, blocks: [{id, type, data}]}`, and its conversion to and from the data of Editor.js. Editor.js adds service
// fields (`time`, its own `version`, block `tunes`) and keeps some blocks in a richer shape than schema version 1;
// toPostDocument drops and flattens them, toEditorData gives Editor.js back what it needs to render the document.
import type { OutputBlockData, OutputData } from '@editorjs/editorjs'
import { galleryMaxItems } from '../utils/gallery-layout'
import { codeMaxLength, isCodeLanguage, type CodeLanguage } from '../utils/code-languages'
import { pollData } from '../utils/polls'
import { formulaMaxLength } from '../utils/formula'
import { normalizeTable } from '../utils/table'
import { cleanInline } from './inline'
import { reconcileFootnotes } from './footnotes'
import { numberValueMaxLength, personNameMaxLength, plainText } from './person'
import { postIdPattern } from './embedded-post'
import { footnoteEntries, footnotesMaxItems, withoutMarkers, type FootnoteEntry } from '../utils/footnotes'

/** The schema version the client writes (ADR-0023, Platform.Modules.Editor BlockSchemas.V1). */
export const documentVersion = 1

export interface ParagraphBlock {
  id: string
  type: 'paragraph'
  data: { text: string }
}

export interface HeaderBlock {
  id: string
  type: 'header'
  data: { text: string; level: 2 | 3 }
}

export interface ListBlock {
  id: string
  type: 'list'
  /**
   * `levels` gives each item's nesting, 0 (top) or 1 (under the item above), or is empty when every item is at the
   * top (ADR-0033). The client writes it empty in that case, as the server's default for documents without it.
   */
  data: { style: 'unordered' | 'ordered'; items: string[]; levels: ListLevel[] }
}

/** Nesting of a list item: 0 at the top, 1 under the item above (E05-04, ADR-0033). */
export type ListLevel = 0 | 1

/** The deepest list level (Platform.Modules.Editor BlockSchemas.MaxListLevel). */
export const maxListLevel: ListLevel = 1

export interface QuoteBlock {
  id: string
  type: 'quote'
  data: { text: string; caption: string }
}

export interface DelimiterBlock {
  id: string
  type: 'delimiter'
  data: Record<string, never>
}

/**
 * One uploaded image and its caption (E05-06, ADR-0049): the file id the media service gave, the picture's size in
 * pixels (its proportions hold the place on the page) and the caption in inline HTML.
 */
export interface ImageBlock {
  id: string
  type: 'image'
  data: { media: string; width: number; height: number; caption: string }
}

/**
 * Several uploaded pictures in the author's order and one caption (E05-12, ADR-0133): each picture as in an image
 * block, from 1 to galleryMaxItems of them.
 */
export interface GalleryBlock {
  id: string
  type: 'gallery'
  data: { items: { media: string; width: number; height: number }[]; caption: string }
}

/**
 * One uploaded video and its caption (E06-14, ADR-0136): the file id the media service gave. The server makes the
 * qualities and the poster (ADR-0135); the document holds neither.
 */
export interface VideoBlock {
  id: string
  type: 'video'
  data: { media: string; caption: string }
}

/**
 * One uploaded audio file and its caption (E05-18, ADR-0158): the page plays it from the API in the browser's player.
 */
export interface AudioBlock {
  id: string
  type: 'audio'
  data: { media: string; caption: string }
}

/**
 * One attached file (E05-18, ADR-0158): its id, and the name and size of the upload (the server refuses others), shown
 * with a type icon and «Скачать»; the download goes under the same name.
 */
export interface AttachedFileBlock {
  id: string
  type: 'file'
  data: { media: string; name: string; size: number }
}

/**
 * A person's card (E05-19, ADR-0159): the photo (an upload of the author, '' for none), the name in plain text and a
 * caption in inline HTML.
 */
export interface PersonBlock {
  id: string
  type: 'person'
  data: { photo: string; name: string; caption: string }
}

/** A big number (E05-19, ADR-0159): the value in plain text («42 %») and its caption in inline HTML. */
export interface NumberBlock {
  id: string
  type: 'number'
  data: { value: string; caption: string }
}

/** A card of another post of the platform (E05-20, ADR-0160): the post's id alone; the server draws the card. */
export interface EmbeddedPostBlock {
  id: string
  type: 'embeddedPost'
  data: { post: string }
}

export type PostBlock =
  | EmbeddedPostBlock
  | ParagraphBlock
  | HeaderBlock
  | ListBlock
  | QuoteBlock
  | DelimiterBlock
  | ImageBlock
  | GalleryBlock
  | VideoBlock
  | AudioBlock
  | AttachedFileBlock
  | EmbedBlock
  | LinkBlock
  | CodeBlock
  | PollBlock
  | NoteBlock
  | FormulaBlock
  | FootnotesBlock
  | TableBlock
  | PersonBlock
  | NumberBlock

/**
 * A table (E05-28, ADR-0153): rows of cells in inline HTML, cleaned as a paragraph's text and without footnote markers,
 * every row with the same number of cells; the first row is a heading row when withHeadings is set.
 */
export interface TableBlock {
  id: string
  type: 'table'
  data: { withHeadings: boolean; content: string[][] }
}

/**
 * The list of footnotes and sources (E05-27, ADR-0152): the entries the markers of the text point to
 * (`<sup data-footnote="<id>"></sup>`), in the order of their first markers; always the last block, and only when the
 * text has markers (reconcileFootnotes).
 */
export interface FootnotesBlock {
  id: string
  type: 'footnotes'
  data: { items: FootnoteEntry[] }
}

/**
 * A formula (E05-26, ADR-0151): LaTeX source as plain text, exactly as typed. The site's server draws it for the reader;
 * the drawing (`html`) is never part of the document the editor saves.
 */
export interface FormulaBlock {
  id: string
  type: 'formula'
  data: { latex: string }
}

/**
 * A callout, a warning or a spoiler (E05-17, ADR-0147): one text in inline HTML, cleaned as a paragraph's, in a box of
 * its kind; the post page shows a spoiler's text only once the reader opens it.
 */
export interface NoteBlock {
  id: string
  type: 'callout' | 'warning' | 'spoiler'
  data: { text: string }
}

/**
 * A poll (E05-16, ADR-0146): a question, 2 to 10 options of plain text, and its settings. The ids of the poll and of
 * its options are the server's ('' for new ones): it gives them when the post is saved and keeps only those of this
 * post's polls, so the editor carries them over unchanged. The votes are not in the document.
 */
export interface PollBlock {
  id: string
  type: 'poll'
  data: {
    poll: string
    question: string
    options: { id: string; text: string }[]
    anonymous: boolean
    multiple: boolean
  }
}

/**
 * Code in a language of the allow list (E05-15, ADR-0145): plain text exactly as typed, never markup, so indentation,
 * spaces and tabs stay; `plain` is code without highlighting.
 */
export interface CodeBlock {
  id: string
  type: 'code'
  data: { code: string; language: CodeLanguage }
}

/**
 * The content of an outside service (E05-14, ADR-0140): the service of the allow list and the content's id the server
 * recognised in the link, or `link` and no id for a link the list does not embed (a card). The player's address is
 * never kept: the page builds it from the service and the id (utils/embeds.ts).
 */
export interface EmbedBlock {
  id: string
  type: 'embed'
  data: { service: string; id: string; url: string; title: string; caption: string }
}

/**
 * A link as a card (E05-13, ADR-0144): the title, description, site name and picture (an upload of the author, '' for
 * none) are what the server read for the link when the post was saved, never what the editor sent; a link without a
 * preview keeps only its address. Editor.js calls the tool `linkCard` (its inline link tool is `link`).
 */
export interface LinkBlock {
  id: string
  type: 'link'
  data: { url: string; title: string; description: string; siteName: string; image: string }
}

/** The Editor.js tool of a document block type, where the two names differ. */
const toolOf: Partial<Record<string, string>> = { link: 'linkCard' }

export type BlockType = PostBlock['type']

export interface PostDocument {
  version: number
  blocks: PostBlock[]
}

/** A block Editor.js gave that schema version 1 has no place for (a tool added without its schema). */
export class UnsupportedBlockError extends Error {
  constructor(
    readonly blockType: string,
    readonly blockId: string,
  ) {
    super(`Block type "${blockType}" (block ${blockId}) is not in schema version ${documentVersion}`)
    this.name = 'UnsupportedBlockError'
  }
}

export function emptyDocument(): PostDocument {
  return { version: documentVersion, blocks: [] }
}

/** True when the document has no block with any text (the "empty post" check of docs/ui/editor.md). */
export function isEmptyDocument(document: PostDocument): boolean {
  return document.blocks.every(
    (block) =>
      block.type !== 'image' &&
      block.type !== 'gallery' &&
      block.type !== 'video' &&
      block.type !== 'audio' &&
      block.type !== 'file' &&
      block.type !== 'embed' &&
      block.type !== 'link' &&
      blockText(block).trim() === '',
  )
}

/**
 * The anchor of a heading (ADR-0031): `h-` and the block id. The id is kept by the server and by undo and redo, so the
 * anchor stays while the heading's text changes; the reader page and a table of contents link to `#h-<id>`.
 */
export function headerAnchor(blockId: string): string {
  return `h-${blockId}`
}

/** Equal content: same blocks with the same ids, types and data. */
export function sameDocument(a: PostDocument, b: PostDocument): boolean {
  return JSON.stringify(a) === JSON.stringify(b)
}

/** The block's text without markup, all fields joined: what the reader sees. */
export function blockText(block: PostBlock): string {
  switch (block.type) {
    case 'paragraph':
    case 'header':
      return stripTags(block.data.text)
    case 'quote':
      return stripTags(`${block.data.text} ${block.data.caption}`)
    case 'list':
      return stripTags(block.data.items.join(' '))
    case 'delimiter':
      return ''
    case 'image':
    case 'gallery':
    case 'video':
    case 'audio':
      return stripTags(block.data.caption)
    case 'file':
      return block.data.name
    case 'embed':
      return `${block.data.title} ${stripTags(block.data.caption)}`.trim()
    case 'link':
      return block.data.title
    case 'code':
      return block.data.code
    case 'poll':
      return [block.data.question, ...block.data.options.map((o) => o.text)].join(' ')
    case 'callout':
    case 'warning':
    case 'spoiler':
      return stripTags(block.data.text)
    case 'formula':
      return block.data.latex
    case 'footnotes':
      return stripTags(block.data.items.map((item) => item.text).join(' '))
    case 'table':
      return stripTags(block.data.content.map((row) => row.join(' ')).join(' '))
    case 'person':
      return `${block.data.name} ${stripTags(block.data.caption)}`.trim()
    case 'number':
      return `${block.data.value} ${stripTags(block.data.caption)}`.trim()
    // The embedded post's text is its own (ADR-0160).
    case 'embeddedPost':
      return ''
  }
}

function stripTags(html: string): string {
  return html
    .replace(/<br\s*\/?>/gi, ' ')
    .replace(/<[^>]*>/g, '')
    .replace(/&nbsp;/g, ' ')
}

/** Editor.js output to the schema format, fields in schema order, nothing else; text fields cleaned (cleanInline). */
export function toPostDocument(output: OutputData): PostDocument {
  return { version: documentVersion, blocks: reconcileFootnotes(output.blocks.flatMap(toPostBlock)) }
}

// An image or video block without an uploaded file (on its way, or its upload failed) is left out, as is a video whose
// processing failed (video.ts gives no file for it): the document stays valid.
function toPostBlock(block: OutputBlockData): PostBlock | PostBlock[] {
  const id = block.id ?? ''
  const data = (block.data ?? {}) as Record<string, unknown>
  switch (block.type) {
    case 'paragraph':
      return { id, type: 'paragraph', data: { text: text(data.text) } }
    case 'header':
      return { id, type: 'header', data: { text: text(data.text), level: data.level === 3 ? 3 : 2 } }
    case 'list':
      return {
        id,
        type: 'list',
        data: {
          style: data.style === 'ordered' ? 'ordered' : 'unordered',
          ...listItems(data.items, data.levels),
        },
      }
    case 'quote':
      return { id, type: 'quote', data: { text: text(data.text), caption: text(data.caption) } }
    case 'delimiter':
      return { id, type: 'delimiter', data: {} }
    case 'image':
      return typeof data.media === 'string' && data.media !== '' && pixels(data.width) && pixels(data.height)
        ? {
            id,
            type: 'image',
            data: { media: data.media, width: data.width, height: data.height, caption: text(data.caption) },
          }
        : []
    case 'gallery': {
      const items = galleryItems(data.items)
      return items.length > 0 ? { id, type: 'gallery', data: { items, caption: text(data.caption) } } : []
    }
    case 'video':
      return typeof data.media === 'string' && data.media !== ''
        ? { id, type: 'video', data: { media: data.media, caption: text(data.caption) } }
        : []
    // An audio or file block without an uploaded file (still empty, on its way, or failed) is left out (attachment.ts).
    case 'audio':
      return typeof data.media === 'string' && data.media !== ''
        ? { id, type: 'audio', data: { media: data.media, caption: text(data.caption) } }
        : []
    case 'file':
      return typeof data.media === 'string' &&
        data.media !== '' &&
        typeof data.size === 'number' &&
        Number.isInteger(data.size) &&
        data.size > 0
        ? {
            id,
            type: 'file',
            data: {
              media: data.media,
              name: typeof data.name === 'string' ? data.name : '',
              size: data.size,
            },
          }
        : []
    // An embed block without a recognised link (still empty, on its way, or its link failed) is left out (embed.ts).
    case 'embed':
      return typeof data.service === 'string' &&
        data.service !== '' &&
        typeof data.url === 'string' &&
        data.url !== ''
        ? {
            id,
            type: 'embed',
            data: {
              service: data.service,
              id: typeof data.id === 'string' ? data.id : '',
              url: data.url,
              title: typeof data.title === 'string' ? data.title : '',
              caption: text(data.caption),
            },
          }
        : []
    // A link card without a link (still empty, on its way, or its link failed) is left out (link-card.ts). The card's
    // fields go as the tool has them: the server fills them again on saving (ADR-0144).
    case 'linkCard':
      return typeof data.url === 'string' && data.url !== ''
        ? {
            id,
            type: 'link',
            data: {
              url: data.url,
              title: typeof data.title === 'string' ? data.title : '',
              description: typeof data.description === 'string' ? data.description : '',
              siteName: typeof data.siteName === 'string' ? data.siteName : '',
              image: typeof data.image === 'string' ? data.image : '',
            },
          }
        : []
    // Code is kept as typed, never cleaned as HTML (ADR-0145); a block of only white space is left out, as an empty
    // embed is. Line ends are `\n`, as the server stores them.
    case 'code': {
      const code =
        typeof data.code === 'string' ? data.code.replace(/\r\n?/g, '\n').slice(0, codeMaxLength) : ''
      return code.trim() === ''
        ? []
        : {
            id,
            type: 'code',
            data: { code, language: isCodeLanguage(data.language) ? data.language : 'plain' },
          }
    }
    // A poll is plain text (ADR-0146); one without its question or without two different options is left out, so an
    // unfinished poll never makes a save of the draft fail.
    case 'poll': {
      const poll = pollData(data)
      return poll ? { id, type: 'poll', data: poll } : []
    }
    // A box with no text is left out, as empty code is: an empty spoiler would be a button that opens nothing.
    case 'callout':
    case 'warning':
    case 'spoiler': {
      const html = text(data.text)
      return stripTags(html).trim() === '' ? [] : { id, type: block.type, data: { text: html } }
    }
    // A formula is its source as typed (ADR-0151), never cleaned as HTML; one of only white space is left out, as empty
    // code is.
    case 'formula': {
      const latex =
        typeof data.latex === 'string' ? data.latex.replace(/\r\n?/g, '\n').slice(0, formulaMaxLength) : ''
      return latex.trim() === '' ? [] : { id, type: 'formula', data: { latex } }
    }
    // The entries as the server reads them (ADR-0152): text cleaned without markers, an http(s) address or ''.
    case 'footnotes': {
      const items = Array.from(footnoteEntries(data).values())
        .slice(0, footnotesMaxItems)
        .map((entry) => ({ ...entry, text: withoutMarkers(cleanInline(entry.text)) }))
      return { id, type: 'footnotes', data: { items } }
    }
    // Rows padded to the widest one and cut to the limits (ADR-0153); a table with no text in any cell is left out, as an
    // empty callout is.
    case 'table': {
      const content = normalizeTable(data.content).map((row) => row.map((cell) => withoutMarkers(text(cell))))
      return content.some((row) => row.some((cell) => stripTags(cell).trim() !== ''))
        ? { id, type: 'table', data: { withHeadings: data.withHeadings === true, content } }
        : []
    }
    // A card without a name and a number without a value are left out (ADR-0159): the server needs them.
    case 'person': {
      const name = plainText(data.name, personNameMaxLength)
      if (name === '') return []
      const photo = typeof data.photo === 'string' ? data.photo : ''
      return { id, type: 'person', data: { photo, name, caption: text(data.caption) } }
    }
    case 'number': {
      const value = plainText(data.value, numberValueMaxLength)
      return value === '' ? [] : { id, type: 'number', data: { value, caption: text(data.caption) } }
    }
    // An embedded post keeps only the post's id (ADR-0160); a block without one is left out.
    case 'embeddedPost':
      return typeof data.post === 'string' && postIdPattern.test(data.post)
        ? { id, type: 'embeddedPost', data: { post: data.post.toLowerCase() } }
        : []
    default:
      throw new UnsupportedBlockError(block.type, id)
  }
}

/** A side of a picture: a whole number of pixels from 1 to the schema's maximum (BlockSchemas.ImageMaxSide). */
function pixels(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value >= 1 && value <= 20_000
}

// The uploaded pictures of a gallery in order, at most galleryMaxItems; one still on its way is not in the data.
function galleryItems(value: unknown): GalleryBlock['data']['items'] {
  if (!Array.isArray(value)) return []
  return value
    .flatMap((item: unknown) => {
      const { media, width, height } = (item ?? {}) as Record<string, unknown>
      return typeof media === 'string' && media !== '' && pixels(width) && pixels(height)
        ? [{ media, width, height }]
        : []
    })
    .slice(0, galleryMaxItems)
}

// Text fields hold inline HTML; whatever Editor.js kept outside the allow list of ADR-0023 is cleaned here, so the
// document the editor gives is the one the server stores (E05-02, ADR-0028).
function text(value: unknown): string {
  return typeof value === 'string' ? cleanInline(value) : ''
}

/**
 * Items and their levels in schema form (ADR-0033): the first item at the top, an item at most one level under the one
 * above and no deeper than maxListLevel; levels empty when every item is at the top.
 */
export function normalizeLevels(levels: readonly unknown[], count: number): ListLevel[] {
  const result: ListLevel[] = []
  for (let index = 0; index < count; index++) {
    const level = levels[index]
    const previous = index === 0 ? -1 : result[index - 1]!
    const wanted = typeof level === 'number' && Number.isInteger(level) ? level : 0
    result.push(Math.max(0, Math.min(wanted, previous + 1, maxListLevel)) as ListLevel)
  }
  return result.some((level) => level > 0) ? result : []
}

// The list tool of the editor (list.ts) gives strings and their levels. The list plugin of Editor.js (version 2) keeps
// items as `{content, meta, items}` with nesting; nested items follow their parent in reading order, and an item
// deeper than maxListLevel stays at that level.
function listItems(value: unknown, levels: unknown): { items: string[]; levels: ListLevel[] } {
  const items: string[] = []
  const given: number[] = []
  const walk = (list: unknown, depth: number) => {
    if (!Array.isArray(list)) return
    list.forEach((item: unknown, index) => {
      if (typeof item === 'string') {
        items.push(text(item))
        given.push(depth === 0 && Array.isArray(levels) ? Number(levels[index] ?? 0) : depth)
      } else if (item && typeof item === 'object') {
        const nested = item as { content?: unknown; items?: unknown }
        items.push(text(nested.content))
        given.push(depth)
        walk(nested.items, depth + 1)
      }
    })
  }
  walk(value, 0)
  return { items, levels: normalizeLevels(given, items.length) }
}

/** The schema format to the data Editor.js renders. Block ids are kept, so undo and redo keep them too. */
export function toEditorData(document: PostDocument): OutputData {
  return {
    blocks: document.blocks.map((block) => ({
      id: block.id,
      type: toolOf[block.type] ?? block.type,
      data: JSON.parse(JSON.stringify(block.data)) as Record<string, unknown>,
    })),
  }
}

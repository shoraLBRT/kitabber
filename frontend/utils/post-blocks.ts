// The blocks of a post read for drawing (E07-03, ADR-0045): the stored document (ADR-0023, schema version 1) turned
// into what the renderer draws. A block of a type the renderer does not know, or with data it cannot read, becomes an
// `unknown` block drawn as a placeholder, so a document from a newer schema never breaks the page. Text fields go
// through cleanInlineHtml before v-html, then through isolateRtlHtml (utils/bidi.ts).
import { headerAnchor } from '../editor/document'
import { isolateRtlHtml } from './bidi'
import { cleanInlineHtml, type FootnoteMarker, type Mentions } from './inline-html'
import { numberedFootnotes, withoutMarkers, type FootnoteEntry } from './footnotes'
import { t } from '../i18n'
import { linkHashtags } from './hashtags'
import { galleryGrid } from './gallery-layout'
import { videoMasterPath, videoPosterPath } from '../api/media'
import { audioPath, filePath, fileLabelOf, fileSizeText, fileTypeOf, type FileType } from './attachments'
import { embedPlayerUrl, embedServiceOf, linkHost } from './embeds'
import { isCodeLanguage, type CodeLanguage } from './code-languages'
import { pollData, type PollData } from './polls'
import { normalizeTable } from './table'
import type { InjectionKey } from 'vue'

/**
 * The API origin the browser opens the posters of videos from (public.apiBase, '' behind the stand's proxy), given to
 * the renderer by plugins/api.ts; without it the poster's path stays relative to the site.
 */
export const apiBaseKey: InjectionKey<string> = Symbol('apiBase')

export interface ListNode {
  html: string
  children: ListNode[]
}

export type ViewBlock =
  | { kind: 'paragraph'; key: string; html: string }
  | { kind: 'header'; key: string; level: 2 | 3; html: string; anchor: string }
  | { kind: 'list'; key: string; ordered: boolean; items: ListNode[] }
  | { kind: 'quote'; key: string; html: string; caption: string }
  | { kind: 'delimiter'; key: string }
  | { kind: 'image'; key: string; media: string; width: number; height: number; caption: string }
  | { kind: 'gallery'; key: string; rows: GalleryPicture[][]; count: number; caption: string }
  | { kind: 'video'; key: string; media: string; poster: string; master: string; caption: string }
  | { kind: 'audio'; key: string; media: string; src: string; caption: string }
  | {
      kind: 'file'
      key: string
      media: string
      /** The API path of the download, under the file's original name (ADR-0158). */
      href: string
      name: string
      size: string
      type: FileType
      label: string
    }
  | {
      kind: 'embed'
      key: string
      /** The service's name; null for a card. */
      service: string | null
      /** The player built from the service and the id (utils/embeds.ts); null for a card. */
      player: string | null
      shape: 'video' | 'post'
      url: string
      host: string
      title: string
      caption: string
    }
  | {
      kind: 'link'
      key: string
      url: string
      host: string
      title: string
      description: string
      siteName: string
      /** The picture the server copied for the card, a file id of PostView.images; '' for none. */
      image: string
    }
  /** Code as plain text, never markup (E05-15, ADR-0145); a language off the list is drawn as `plain`. */
  | { kind: 'code'; key: string; code: string; language: CodeLanguage }
  /** A poll (E05-16, ADR-0146): its question and options as text; the votes come from the Polls API by `poll`. */
  | { kind: 'poll'; key: string; poll: PollData }
  /**
   * A callout, a warning or a spoiler (E05-17, ADR-0147): its text in cleaned inline HTML, drawn in a box of its kind;
   * a spoiler's text is in the DOM only once the reader opens it (NoteBlock.vue).
   */
  | { kind: 'note'; key: string; note: 'callout' | 'warning' | 'spoiler'; html: string }
  /**
   * A formula (E05-26, ADR-0151): its LaTeX source and the MathML the site's server drew from it (`html`, '' when the
   * source does not parse or the answer did not pass the server); the reader's browser never draws it.
   */
  | { kind: 'formula'; key: string; latex: string; html: string }
  /**
   * The list of footnotes (E05-27, ADR-0152): each with its number, its text in cleaned inline HTML and the address of
   * its source ('' for none); `anchors` false in a feed, where the list has no ids and no back links.
   */
  | { kind: 'footnotes'; key: string; anchors: boolean; items: FootnoteItem[] }
  /**
   * A table (E05-28, ADR-0153): its rows of cells in cleaned inline HTML, padded to one width; the first row is the
   * heading row when `headings` is set. TableBlock.vue draws it in a container that scrolls sideways.
   */
  | { kind: 'table'; key: string; headings: boolean; rows: string[][] }
  /**
   * A person's card (E05-19, ADR-0159): the photo, a file id of PostView.images ('' for none), the name as plain text
   * and the caption in cleaned inline HTML. PersonBlock.vue draws it.
   */
  | { kind: 'person'; key: string; photo: string; name: string; caption: string }
  /** A big number (E05-19, ADR-0159): the value as plain text and its caption in cleaned inline HTML (NumberBlock.vue). */
  | { kind: 'number'; key: string; value: string; caption: string }
  /**
   * Another post of the platform (E05-20, ADR-0160): its id; the card is PostView.embeddedPosts by that id, drawn by
   * EmbeddedPostCard.vue, and a post without one is deleted.
   */
  | { kind: 'embeddedPost'; key: string; post: string }
  | { kind: 'unknown'; key: string; type: string }

/** A footnote drawn in the list at the end of a post. */
export interface FootnoteItem {
  number: number
  html: string
  url: string
}

/** A picture of a gallery (E05-12, ADR-0133) and its place in reading order, from 0. */
export interface GalleryPicture {
  media: string
  width: number
  height: number
  index: number
}

type Data = Record<string, unknown>

const isString = (value: unknown): value is string => typeof value === 'string'

/** A text field cleaned against the whitelist, its hashtags links (ADR-0120), its right-to-left runs isolated (ADR-0068). */
const inlineHtml = (text: string, mentions: Mentions, footnote: FootnoteMarker) =>
  isolateRtlHtml(linkHashtags(cleanInlineHtml(text, mentions, footnote)))

const noFootnotes: FootnoteMarker = () => ''

/** Flat items with levels (ADR-0033) as a tree: an item of level n + 1 goes under the closest item above it. */
export function listTree(
  items: string[],
  levels: number[],
  mentions: Mentions = {},
  footnote: FootnoteMarker = noFootnotes,
): ListNode[] {
  const top: ListNode[] = []
  const path: ListNode[] = []
  items.forEach((text, index) => {
    const node: ListNode = { html: inlineHtml(text, mentions, footnote), children: [] }
    const level = Math.min(Math.max(0, levels[index] ?? 0), path.length)
    path.length = level
    ;(level === 0 ? top : path[level - 1]!.children).push(node)
    path.push(node)
  })
  return top
}

function readBlock(
  type: string,
  data: Data,
  key: string,
  mentions: Mentions,
  footnote: FootnoteMarker,
  notes: Footnotes,
): ViewBlock | null {
  switch (type) {
    case 'paragraph':
      if (!isString(data.text)) return null
      return { kind: 'paragraph', key, html: inlineHtml(data.text, mentions, footnote) }
    case 'header':
      if (!isString(data.text) || (data.level !== 2 && data.level !== 3)) return null
      return {
        kind: 'header',
        key,
        level: data.level,
        html: inlineHtml(data.text, mentions, footnote),
        anchor: headerAnchor(key),
      }
    case 'list': {
      const { style, items, levels = [] } = data
      if (style !== 'ordered' && style !== 'unordered') return null
      if (!Array.isArray(items) || !items.every(isString) || !Array.isArray(levels)) return null
      if (!levels.every((level) => typeof level === 'number')) return null
      return {
        kind: 'list',
        key,
        ordered: style === 'ordered',
        items: listTree(items, levels as number[], mentions, footnote),
      }
    }
    case 'quote':
      if (!isString(data.text)) return null
      return {
        kind: 'quote',
        key,
        html: inlineHtml(data.text, mentions, footnote),
        caption: isString(data.caption) ? inlineHtml(data.caption, mentions, footnote) : '',
      }
    case 'delimiter':
      return { kind: 'delimiter', key }
    case 'image': {
      const { media, width, height, caption } = data
      if (!isString(media) || !isSide(width) || !isSide(height)) return null
      return {
        kind: 'image',
        key,
        media,
        width,
        height,
        caption: isString(caption) ? inlineHtml(caption, mentions, footnote) : '',
      }
    }
    case 'gallery': {
      const { items, caption } = data
      if (!Array.isArray(items) || items.length === 0) return null
      const pictures: GalleryPicture[] = []
      for (const item of items as unknown[]) {
        const { media, width, height } = (item ?? {}) as Data
        if (!isString(media) || !isSide(width) || !isSide(height)) return null
        pictures.push({ media, width, height, index: pictures.length })
      }
      return {
        kind: 'gallery',
        key,
        rows: galleryGrid(pictures),
        count: pictures.length,
        caption: isString(caption) ? inlineHtml(caption, mentions, footnote) : '',
      }
    }
    case 'video': {
      const { media, caption } = data
      if (!isString(media) || media === '') return null
      return {
        kind: 'video',
        key,
        media,
        poster: videoPosterPath(media),
        master: videoMasterPath(media),
        caption: isString(caption) ? inlineHtml(caption, mentions, footnote) : '',
      }
    }
    // E05-18, ADR-0158: an audio file in the browser's player, an attached file as a card with «Скачать».
    case 'audio': {
      const { media, caption } = data
      if (!isString(media) || media === '') return null
      return {
        kind: 'audio',
        key,
        media,
        src: audioPath(media),
        caption: isString(caption) ? inlineHtml(caption, mentions, footnote) : '',
      }
    }
    case 'file': {
      const { media, name, size } = data
      if (!isString(media) || media === '' || typeof size !== 'number' || size < 1) return null
      const shown = isString(name) && name !== '' ? name : t('post.fileUnnamed')
      return {
        kind: 'file',
        key,
        media,
        href: filePath(media),
        name: shown,
        size: fileSizeText(size),
        type: fileTypeOf(shown),
        label: fileLabelOf(shown),
      }
    }
    // E05-14, ADR-0140: the player only from a service of the allow list and an id of its pattern; anything else with
    // an http(s) link is a card, and without one nothing at all.
    case 'embed': {
      const { service, id, url, title, caption } = data
      if (!isString(url) || !/^https?:\/\//i.test(url)) return null
      const known = isString(service) ? embedServiceOf(service) : null
      const player = known && isString(service) && isString(id) ? embedPlayerUrl(service, id) : null
      return {
        kind: 'embed',
        key,
        service: player ? known!.name : null,
        player,
        shape: known?.shape ?? 'video',
        url,
        host: linkHost(url),
        title: isString(title) ? title : '',
        caption: isString(caption) ? inlineHtml(caption, mentions, footnote) : '',
      }
    }
    // E05-13, ADR-0144: a card of plain text the server read, or a plain address when it has none; without an http(s)
    // link nothing at all.
    case 'link': {
      const { url, title, description, siteName, image } = data
      if (!isString(url) || !/^https?:\/\//i.test(url)) return null
      return {
        kind: 'link',
        key,
        url,
        host: linkHost(url),
        title: isString(title) ? title : '',
        description: isString(description) ? description : '',
        siteName: isString(siteName) ? siteName : '',
        image: isString(image) ? image : '',
      }
    }
    case 'code': {
      const { code, language } = data
      if (!isString(code)) return null
      return { kind: 'code', key, code, language: isCodeLanguage(language) ? language : 'plain' }
    }
    // A poll the server has not given an id is not one readers can vote in (a document saved before E05-16 has none).
    case 'poll': {
      const poll = pollData(data)
      return poll && poll.poll !== '' && poll.options.every((o) => o.id !== '')
        ? { kind: 'poll', key, poll }
        : null
    }
    case 'callout':
    case 'warning':
    case 'spoiler':
      if (!isString(data.text) || data.text.trim() === '') return null
      return { kind: 'note', key, note: type, html: inlineHtml(data.text, mentions, footnote) }
    case 'formula':
      if (!isString(data.latex) || data.latex.trim() === '') return null
      return { kind: 'formula', key, latex: data.latex, html: isString(data.html) ? data.html : '' }
    // The list of footnotes (E05-27, ADR-0152): the entries the markers point to, in the order of their numbers; an
    // entry no marker points to is not drawn. Its text has no markers; its source is a link of user content.
    case 'footnotes':
      return {
        kind: 'footnotes',
        key,
        anchors: notes.anchors,
        items: notes.list.map((entry, index) => ({
          number: index + 1,
          html: inlineHtml(withoutMarkers(entry.text), mentions, noFootnotes),
          url: entry.url,
        })),
      }
    case 'table': {
      const rows = normalizeTable(data.content).map((row) =>
        row.map((cell) => inlineHtml(withoutMarkers(cell), mentions, noFootnotes)),
      )
      if (rows.length === 0) return null
      return { kind: 'table', key, headings: data.withHeadings === true, rows }
    }
    // E05-19, ADR-0159: a card without a name and a number without a value are not drawn.
    case 'person': {
      const { photo, name, caption } = data
      if (!isString(name) || name.trim() === '') return null
      return {
        kind: 'person',
        key,
        photo: isString(photo) ? photo : '',
        name,
        caption: isString(caption) ? inlineHtml(caption, mentions, footnote) : '',
      }
    }
    case 'number': {
      const { value, caption } = data
      if (!isString(value) || value.trim() === '') return null
      return {
        kind: 'number',
        key,
        value,
        caption: isString(caption) ? inlineHtml(caption, mentions, footnote) : '',
      }
    }
    // E05-20, ADR-0160: the id alone; the card is PostView.embeddedPosts[post].
    case 'embeddedPost': {
      const { post } = data
      return isString(post) && post !== '' ? { kind: 'embeddedPost', key, post: post.toLowerCase() } : null
    }
    default:
      return null
  }
}

/** A side of a picture in pixels: a positive whole number. */
function isSide(value: unknown): value is number {
  return typeof value === 'number' && Number.isInteger(value) && value > 0
}

/** The footnotes of the document being read: numbered in reading order, and whether they link to each other. */
interface Footnotes {
  list: FootnoteEntry[]
  anchors: boolean
}

/** The id of the n-th footnote in the list, the target of its markers (E05-27, ADR-0152). */
export const footnoteAnchor = (number: number) => `fn-${number}`

/** The id of a footnote's first marker, the target of its back link; a marker used again is `fnref-n-2` and on. */
export const footnoteRefAnchor = (number: number, occurrence = 1) =>
  occurrence === 1 ? `fnref-${number}` : `fnref-${number}-${occurrence}`

/**
 * Draws the markers of a document: the number of its footnote in a `sup`. With anchors, the number is a link to the
 * footnote (DPUB-ARIA `doc-noteref`), described by the footnote's text, and the target of its back link; without them
 * (a feed, where many posts share one page) the number alone. A marker without a numbered footnote is not drawn.
 */
function footnoteMarkers(list: FootnoteEntry[], anchors: boolean): FootnoteMarker {
  const numbers = new Map(list.map((entry, index) => [entry.id, index + 1]))
  const seen = new Map<string, number>()
  return (id, inLink) => {
    const number = numbers.get(id)
    if (number === undefined) return ''
    if (!anchors || inLink) return `<sup class="footnote-ref">${number}</sup>`
    const occurrence = (seen.get(id) ?? 0) + 1
    seen.set(id, occurrence)
    const label = escapeAttribute(t('footnotes.marker', { number }))
    return (
      `<sup class="footnote-ref"><a href="#${footnoteAnchor(number)}" id="${footnoteRefAnchor(number, occurrence)}" ` +
      `role="doc-noteref" aria-label="${label}" aria-describedby="${footnoteAnchor(number)}">${number}</a></sup>`
    )
  }
}

function escapeAttribute(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
}

/** How a document is drawn: `anchors` false in a feed, where the ids of footnotes would repeat on one page. */
export interface ViewOptions {
  anchors?: boolean
}

/** The blocks of a stored document in order; anything that is not a document gives no blocks. */
export function viewBlocks(
  document: unknown,
  mentions: Mentions = {},
  { anchors = true }: ViewOptions = {},
): ViewBlock[] {
  const blocks = (document as { blocks?: unknown } | null)?.blocks
  if (!Array.isArray(blocks)) return []
  const notes: Footnotes = { list: numberedFootnotes(document), anchors }
  const footnote = footnoteMarkers(notes.list, anchors)
  return blocks.map((block: unknown, index) => {
    const { id, type, data } = (block ?? {}) as { id?: unknown; type?: unknown; data?: unknown }
    const key = isString(id) && id.length > 0 ? id : `block-${index}`
    const kind = isString(type) ? type : ''
    const read =
      data && typeof data === 'object' ? readBlock(kind, data as Data, key, mentions, footnote, notes) : null
    return read ?? { kind: 'unknown', key, type: kind }
  })
}

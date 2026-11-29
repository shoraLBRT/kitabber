// The table of contents of a long read (E07-15, ADR-0154): its H2 and H3 headings in reading order, each leading to
// the heading's anchor `h-<block id>` (ADR-0031), which PostBlocks gives the heading. A post shows the table only with
// at least TOC_MIN_HEADINGS headings. The current section is the last heading above the reading line.
import type { InjectionKey, Ref } from 'vue'
import { headerAnchor } from '../editor/document'

export interface TocEntry {
  /** The heading's anchor, the id of its element. */
  id: string
  level: 2 | 3
  /** The heading's text without markup. */
  text: string
}

/** Fewer headings than this give no table of contents (ADR-0154). */
export const TOC_MIN_HEADINGS = 3

/** The reading line, as a share of the window's height from its top: the section whose heading is above it is current. */
export const READING_LINE = 0.4

const entities: Record<string, string> = { amp: '&', lt: '<', gt: '>', quot: '"', '#39': "'", nbsp: ' ' }

// The heading's inline HTML is cleaned by the allow list (ADR-0023): its tags go, a line break is a space.
function plain(html: string): string {
  return html
    .replace(/<br\s*\/?>/gi, ' ')
    .replace(/<[^>]*>/g, '')
    .replace(/&(amp|lt|gt|quot|#39|nbsp);/g, (_, name: string) => entities[name]!)
    .replace(/\s+/g, ' ')
    .trim()
}

/** The headings of a stored document; anything that is not a document has none. */
export function tocEntries(document: unknown): TocEntry[] {
  const blocks = (document as { blocks?: unknown } | null)?.blocks
  if (!Array.isArray(blocks)) return []
  const entries: TocEntry[] = []
  blocks.forEach((block: unknown, index) => {
    const { id, type, data } = (block ?? {}) as {
      id?: unknown
      type?: unknown
      data?: { text?: unknown; level?: unknown }
    }
    if (type !== 'header' || typeof data?.text !== 'string' || (data.level !== 2 && data.level !== 3)) return
    const text = plain(data.text)
    if (!text) return
    const key = typeof id === 'string' && id.length > 0 ? id : `block-${index}`
    entries.push({ id: headerAnchor(key), level: data.level, text })
  })
  return entries
}

/** The table of contents is shown: the post has enough headings (ADR-0154). */
export function hasToc(entries: readonly TocEntry[]): boolean {
  return entries.length >= TOC_MIN_HEADINGS
}

/**
 * The current section: the last heading whose top is above `line` (pixels from the window's top); `null` while the
 * reader is above the first heading.
 */
export function activeHeading(tops: readonly { id: string; top: number }[], line: number): string | null {
  let active: string | null = null
  for (const { id, top } of tops) {
    if (top <= line) active = id
    else break
  }
  return active
}

/**
 * Scrolls the page to a heading, smoothly unless the reader asks for less motion, and moves the focus to it without
 * scrolling again, so Tab goes on from the section.
 */
export function goToHeading(id: string): void {
  const heading = document.getElementById(id)
  if (!heading) return
  const reduced = window.matchMedia?.('(prefers-reduced-motion: reduce)').matches ?? false
  heading.scrollIntoView({ behavior: reduced ? 'auto' : 'smooth', block: 'start' })
  heading.focus({ preventScroll: true })
  history.replaceState(history.state, '', `#${id}`)
}

/** What the post page tells the shell's right column (default layout) to show: the table and the current section. */
export interface PostTocSlot {
  entries: TocEntry[]
  active: string | null
}

/** The right column's place for the table of contents, provided by the default layout (ADR-0154). */
export const postTocKey: InjectionKey<Ref<PostTocSlot | null>> = Symbol('post-toc')

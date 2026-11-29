// Footnotes and the list of sources (E05-27, ADR-0152). A marker in a text field is `<sup data-footnote="<id>"></sup>`:
// the id alone, no text. Its entry — the footnote's text in inline HTML and the address of its source, if any — is in
// the one `footnotes` block at the end of the document. Numbers are never stored: they are the order of the first
// marker of each entry in reading order, so moving text renumbers. The server puts every saved document right (a marker
// without an entry and an entry without a marker go, Footnotes.cs); the editor does the same before saving.

/** A footnote's entry in the `footnotes` block. */
export interface FootnoteEntry {
  id: string
  /** Inline HTML, cleaned as a paragraph's, without markers. */
  text: string
  /** The absolute http(s) address of the source, or ''. */
  url: string
}

/** The most entries one post holds (Footnotes.MaxItems on the server). */
export const footnotesMaxItems = 200

/** The longest text of a footnote, in characters a reader sees (Footnotes.TextMaxLength). */
export const footnoteTextMaxLength = 1000

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** The id of a `<sup data-footnote="…">` tag, or null when the tag is not a marker. */
export function footnoteId(tag: string): string | null {
  const match = /\sdata-footnote\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))/i.exec(tag)
  const id = (match?.[1] ?? match?.[2] ?? match?.[3] ?? '').trim()
  return uuid.test(id) ? id.toLowerCase() : null
}

/** A marker as it is stored. */
export function footnoteMarkerHtml(id: string): string {
  return `<sup data-footnote="${id}"></sup>`
}

const marker = /<sup data-footnote="([0-9a-f-]{36})"><\/sup>/gi

/** The ids of the markers of cleaned inline HTML, in reading order. */
export function markerIds(html: string): string[] {
  return Array.from(html.matchAll(marker), (match) => match[1]!.toLowerCase())
}

/** Cleaned inline HTML without the markers whose ids `keep` refuses. */
export function withoutMarkers(html: string, keep: (id: string) => boolean = () => false): string {
  return html.replace(marker, (whole, id: string) => (keep(id.toLowerCase()) ? whole : ''))
}

interface AnyBlock {
  id?: unknown
  type?: unknown
  data?: unknown
}

/** The inline HTML fields of a block's data that may hold markers: text, caption and a list's items. */
function inlineFields(data: Record<string, unknown>): string[] {
  const fields: string[] = []
  for (const name of ['text', 'caption'])
    if (typeof data[name] === 'string') fields.push(data[name] as string)
  if (Array.isArray(data.items))
    for (const item of data.items) if (typeof item === 'string') fields.push(item)
  return fields
}

/** The entries of a footnotes block's data that can be read, by id. */
export function footnoteEntries(data: unknown): Map<string, FootnoteEntry> {
  const entries = new Map<string, FootnoteEntry>()
  const items = (data as { items?: unknown } | null)?.items
  if (!Array.isArray(items)) return entries
  for (const item of items as unknown[]) {
    const { id, text, url } = (item ?? {}) as Record<string, unknown>
    if (typeof id !== 'string' || !uuid.test(id)) continue
    entries.set(id.toLowerCase(), {
      id: id.toLowerCase(),
      text: typeof text === 'string' ? text : '',
      url: typeof url === 'string' && /^https?:\/\//i.test(url) ? url : '',
    })
  }
  return entries
}

/**
 * The numbered footnotes of a document: the entries its markers point to, in the order of their first markers, from 1.
 * A marker without an entry and an entry without a marker have no number. Only text fields count; a code block's
 * text is text.
 */
export function numberedFootnotes(document: unknown): FootnoteEntry[] {
  const blocks = (document as { blocks?: unknown } | null)?.blocks
  if (!Array.isArray(blocks)) return []
  const list = (blocks as AnyBlock[]).find((block) => block?.type === 'footnotes')
  if (!list) return []
  const entries = footnoteEntries(list.data)
  const order: FootnoteEntry[] = []
  const seen = new Set<string>()
  for (const block of blocks as AnyBlock[]) {
    if (!block || block === list || block.type === 'code' || block.type === 'formula') continue
    const data = block.data && typeof block.data === 'object' ? (block.data as Record<string, unknown>) : {}
    for (const field of inlineFields(data))
      for (const id of markerIds(field)) {
        const entry = entries.get(id)
        if (entry && !seen.has(id)) {
          seen.add(id)
          order.push(entry)
        }
      }
  }
  return order
}

/** The text of inline HTML without its markup, entities decoded: the name of a source. */
export function plainText(html: string): string {
  return html
    .replace(/<br\s*\/?>/gi, ' ')
    .replace(/<[^>]*>/g, '')
    .replace(/&lt;/g, '<')
    .replace(/&gt;/g, '>')
    .replace(/&quot;/g, '"')
    .replace(/&#39;|&apos;/g, "'")
    .replace(/&nbsp;/g, ' ')
    .replace(/&amp;/g, '&')
    .replace(/\s+/g, ' ')
    .trim()
}

/** The sources of a document's footnotes that have an address, in footnote order (schema.org `citation`). */
export function footnoteSources(document: unknown): { name: string; url: string }[] {
  return numberedFootnotes(document)
    .filter((entry) => entry.url !== '')
    .map((entry) => ({ name: plainText(entry.text) || entry.url, url: entry.url }))
}

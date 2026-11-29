// Mentions and hashtags typed in the editor (E05-21, ADR-0148). `@` and the start of a name, or `#` and the start of a
// tag, right before the caret open the suggestion (EditorSuggestions.vue). A picked blog becomes
// `<a data-mention="<blog id>">@Имя</a>`: the server keeps the id alone, and the editor shows the blog's current name
// again when a draft comes back (withMentionLabels). A picked tag is plain text: hashtags are read from the text.
import type { PostDocument } from './document'
import { mentionLabel, type Mentions } from '../utils/inline-html'
import { t } from '../i18n'

/** The longest query after `@` or `#` the suggestion still follows. */
export const triggerMaxLength = 64

/** What the text before the caret asks for: blogs after `@`, tags after `#`. */
export interface Trigger {
  kind: 'blog' | 'tag'
  /** What was typed after the sign. */
  query: string
  /** Where the sign is in the text. */
  start: number
}

// The sign starts the text or follows a space or an opening bracket, so `mail@host` and `page#part` ask for nothing.
const pattern = new RegExp(`(?:^|[\\s\\u00a0(«"])([@#])([\\p{L}\\p{M}\\p{N}_]{1,${triggerMaxLength}})$`, 'u')

/** The trigger that ends at `caret` in `text`, or null when the text there asks for nothing. */
export function triggerIn(text: string, caret: number): Trigger | null {
  const match = pattern.exec(text.slice(0, caret))
  if (!match) return null
  const [, sign, query] = match
  return { kind: sign === '@' ? 'blog' : 'tag', query: query!, start: caret - query!.length - 1 }
}

const stored = /<a data-mention="([0-9a-f-]{36})"><\/a>/gi

function escapeText(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
}

/** The inline HTML of a mention as the editor holds it: the id and the name to show. */
export function mentionElementHtml(id: string, label: string): string {
  return `<a data-mention="${id}">${escapeText(label)}</a>`
}

function labelled(html: string, mentions: Mentions): string {
  return html.replace(stored, (_, id: string) => {
    const blog = mentions[id.toLowerCase()]
    return mentionElementHtml(id.toLowerCase(), blog ? mentionLabel(blog) : t('mention.gone'))
  })
}

/**
 * A stored document with the name of every mention written in for the editor: the server keeps the id alone
 * (ADR-0148), and the editor shows the blog as it is now. Only the text fields hold mentions; a code block stays as is.
 */
export function withMentionLabels(document: PostDocument, mentions: Mentions | undefined): PostDocument {
  const known = mentions ?? {}
  return {
    ...document,
    blocks: document.blocks.map((block) => {
      const data: Record<string, unknown> = { ...block.data }
      for (const field of ['text', 'caption']) {
        if (typeof data[field] === 'string') data[field] = labelled(data[field] as string, known)
      }
      // A list's items are strings; a footnote's entry (ADR-0152) holds its text.
      if (Array.isArray(data.items))
        data.items = data.items.map((item: unknown) =>
          typeof item === 'string'
            ? labelled(item, known)
            : block.type === 'footnotes' && item && typeof (item as { text?: unknown }).text === 'string'
              ? { ...item, text: labelled((item as { text: string }).text, known) }
              : item,
        )
      return { ...block, data } as typeof block
    }),
  }
}

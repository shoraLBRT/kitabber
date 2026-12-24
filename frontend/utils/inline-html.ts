// The inline HTML of a block's text drawn on the reader side (E07-03, ADR-0045): the whitelist of ADR-0023 checked a
// second time before v-html. The server already stores the text cleaned, so this pass changes nothing in a stored
// post; it keeps the renderer safe for any document it is given (a preview, a future source) and gives the markup the
// same shape on the server and in the browser. A tag outside the whitelist is dropped and its text kept, loose `<` and
// `>` are escaped, every opened tag is closed.

// A mention (E05-21, ADR-0148) is `<a data-mention="<blog id>"></a>`: it is drawn from the id and PostView.mentions.
// A footnote marker (E05-27, ADR-0152) is `<sup data-footnote="<id>"></sup>`: drawn by the `footnote` callback from its
// id (its number, utils/post-blocks.ts); without the callback, or when it gives '', it is not drawn.
import { t } from '../i18n'
// A formula in the line (E05-26b, ADR-0151) is `<span data-formula="">LaTeX</span>`: drawn by the `formula` callback
// from its source; without the callback it is its source as text.
import { footnoteId } from './footnotes'
import { isFormulaTag } from './formula'

const plainTags = new Set(['b', 'strong', 'i', 'em', 'mark'])

/** The `rel` of every link in a post (ADR-0023). */
export const linkRel = 'nofollow ugc noopener noreferrer'

const entities: Record<string, string> = { amp: '&', lt: '<', gt: '>', quot: '"', '#39': "'", apos: "'" }

/** The text of escaped HTML. */
export function decodeEntities(value: string): string {
  return value.replace(/&(amp|lt|gt|quot|#39|apos);/g, (_, name: string) => entities[name]!)
}

function escapeAttribute(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/"/g, '&quot;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
}

/** The `href` of an `<a …>` tag if its scheme is allowed (http, https, mailto), otherwise null. */
function allowedHref(tag: string): string | null {
  const match = /\shref\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))/i.exec(tag)
  if (!match) return null
  const href = decodeEntities(match[1] ?? match[2] ?? match[3] ?? '').trim()
  return /^(https?|mailto):/i.test(href) ? href : null
}

/** A blog a post mentions, as it is now (PostView.mentions, E05-21, ADR-0148). */
export interface MentionedBlog {
  id: string
  name: string | null
  nickname: string | null
}

/** The blogs a post mentions by the id each mention holds. */
export type Mentions = Readonly<Record<string, MentionedBlog>>

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i

/** The blog id of a mention's `<a data-mention="…">` tag, or null when the tag is not a mention. */
export function mentionId(tag: string): string | null {
  const match = /\sdata-mention\s*=\s*(?:"([^"]*)"|'([^']*)'|([^\s"'>]+))/i.exec(tag)
  const id = (match?.[1] ?? match?.[2] ?? match?.[3] ?? '').trim()
  return uuid.test(id) ? id.toLowerCase() : null
}

/** The name a mention shows: `@` and the blog's name as it is now, else its nickname. */
export function mentionLabel(blog: Pick<MentionedBlog, 'name' | 'nickname'>): string {
  return `@${blog.name?.trim() || blog.nickname || t('mention.untitled')}`
}

function escapeText(value: string): string {
  return value.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
}

/**
 * A mention drawn from the blog's id alone (ADR-0148): the text inside the stored tag is never shown. A blog of
 * `mentions` is a link to it with its current name; a blog that is gone is «удалённый аккаунт», not a link.
 */
function mentionHtml(id: string, mentions: Mentions): string {
  const blog = mentions[id]
  if (!blog) return `<span class="mention mention--gone">${escapeText(t('mention.gone'))}</span>`
  const href = `/u/${encodeURIComponent(blog.nickname ?? blog.id)}`
  return `<a href="${href}" class="mention" data-mention="${id}">${escapeText(mentionLabel(blog))}</a>`
}

/** Draws a footnote marker from its id: its number (as a link unless `inLink`), or '' to leave it out. */
export type FootnoteMarker = (id: string, inLink: boolean) => string

/** Draws a formula in the line from its LaTeX source: safe HTML. */
export type FormulaDrawer = (source: string) => string

export function cleanInlineHtml(
  html: string,
  mentions: Mentions = {},
  footnote: FootnoteMarker = () => '',
  formula: FormulaDrawer = escapeText,
): string {
  const out: string[] = []
  const open: string[] = []
  /** Inside a mention: its text is skipped up to its `</a>`. */
  let inMention = false
  /** Inside a footnote marker: whatever is in it is skipped up to its `</sup>`. */
  let inFootnote = false
  /** The source of the formula being read up to its `</span>`, or null outside one; tags in it are skipped. */
  let source: string | null = null
  // A tag is `<` and a letter (or `/` and a letter); anything else with `<` is text.
  const tokens = html.split(/(<\/?[a-zA-Z][^<>]*>)/)
  tokens.forEach((token, index) => {
    if (inMention) {
      if (index % 2 === 1 && /^<\/a\s*>/i.test(token)) inMention = false
      return
    }
    if (inFootnote) {
      if (index % 2 === 1 && /^<\/sup\s*>/i.test(token)) inFootnote = false
      return
    }
    if (source !== null) {
      if (index % 2 === 0) source += decodeEntities(token)
      else if (/^<\/span\s*>/i.test(token)) {
        out.push(formula(source))
        source = null
      }
      return
    }
    if (index % 2 === 0) {
      out.push(token.replace(/</g, '&lt;').replace(/>/g, '&gt;'))
      return
    }
    const [, slash, rawName] = /^<(\/?)([a-zA-Z][a-zA-Z0-9]*)/.exec(token)!
    const name = rawName!.toLowerCase()
    if (name === 'a' && !slash && !open.includes('a') && mentionId(token) !== null) {
      out.push(mentionHtml(mentionId(token)!, mentions))
      inMention = true
      return
    }
    if (name === 'sup' && !slash && footnoteId(token) !== null) {
      // Inside a link the number is drawn without a link of its own: a link in a link is not valid HTML.
      out.push(footnote(footnoteId(token)!, open.includes('a')))
      inFootnote = true
      return
    }
    if (isFormulaTag(token)) {
      source = ''
      return
    }
    if (name === 'br') {
      if (!slash) out.push('<br>')
      return
    }
    if (!plainTags.has(name) && name !== 'a') return
    if (slash) {
      const at = open.lastIndexOf(name)
      if (at < 0) return
      while (open.length > at) out.push(`</${open.pop()}>`)
      return
    }
    if (name === 'a') {
      const href = allowedHref(token)
      // A link inside a link is not valid HTML: the browser would split it, and the server and the client would differ.
      if (href === null || open.includes('a')) return
      out.push(`<a href="${escapeAttribute(href)}" rel="${linkRel}">`)
    } else {
      out.push(`<${name}>`)
    }
    open.push(name)
  })
  while (open.length > 0) out.push(`</${open.pop()}>`)
  return out.join('')
}

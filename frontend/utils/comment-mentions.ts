// Mentions in a comment (E09-11, ADR-0165, docs/ui/comments.md). A comment's text is plain text; a mention in it is the
// markup of a post's mention (ADR-0148), `<a data-mention="<blog id>"></a>`: the server keeps the id alone and the
// reader sees the blog's current name from `CommentView.mentions`. The form's field shows `@Имя` instead and remembers
// which blog each picked name stands for; the text sent (and kept in the draft) is `<a data-mention="id">@Имя</a>`, so
// a draft keeps its mentions over a reload. A picked name changed by hand is plain text again.
import { mentionLabel, type Mentions } from './inline-html'
import { t } from '../i18n'

/** The names picked in a field and the blogs they stand for. */
export type PickedMentions = ReadonlyMap<string, string>

const written =
  /<a data-mention="([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})">([^<]*)<\/a>/g

/** The name a field shows for a blog: as a mention draws it, without `<`, which the stored form cannot hold. */
export function fieldLabel(blog: { name: string | null; nickname: string | null }): string {
  return mentionLabel(blog).replace(/</g, '')
}

function escapeRegExp(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')
}

/** The text to send: every picked name in the field written as the mention of its blog. */
export function composeMentions(text: string, picked: PickedMentions): string {
  if (picked.size === 0) return text
  const labels = [...picked.keys()].filter((label) => label.length > 1).sort((a, b) => b.length - a.length)
  if (labels.length === 0) return text
  // A name ends where a word does: `@Анна` in `@Анната` is not a mention.
  const pattern = new RegExp(`(?:${labels.map(escapeRegExp).join('|')})(?![\\p{L}\\p{M}\\p{N}_])`, 'gu')
  return text.replace(pattern, (label) => `<a data-mention="${picked.get(label)}">${label}</a>`)
}

/** The text as the server keeps it: each mention the blog's id alone, as `CommentMentions.Normalize` does. */
export function storedForm(text: string): string {
  return text.replace(written, (_, id: string) => `<a data-mention="${id.toLowerCase()}"></a>`)
}

/**
 * A stored or sent text taken apart for a field: the names it shows and the blogs they stand for. A mention of a blog
 * in `mentions` shows the blog's current name, else the name written inside it; a blog that is gone is plain text.
 */
export function splitMentions(
  stored: string,
  mentions: Mentions = {},
): { text: string; picked: Map<string, string> } {
  const picked = new Map<string, string>()
  const text = stored.replace(written, (_, raw: string, inner: string) => {
    const id = raw.toLowerCase()
    const blog = mentions[id]
    const label = blog ? fieldLabel(blog) : inner
    if (!label) return t('mention.gone')
    picked.set(label, id)
    return label
  })
  return { text, picked }
}

/** A piece of a comment's text as the page draws it. */
export type CommentTextPart =
  { kind: 'text'; text: string } | { kind: 'mention'; id: string; label: string; href: string | null }

/**
 * The text of a comment in pieces: plain text, and mentions drawn from the blog's id — a link to the blog with its
 * current name; a mention still being sent, its blog not yet named by the server, the name written inside it; a blog
 * that is gone, «удалённый аккаунт» without a link.
 */
export function commentTextParts(text: string, mentions: Mentions = {}): CommentTextPart[] {
  const parts: CommentTextPart[] = []
  let at = 0
  for (const match of text.matchAll(written)) {
    if (match.index > at) parts.push({ kind: 'text', text: text.slice(at, match.index) })
    const id = match[1]!.toLowerCase()
    const blog = mentions[id]
    const inner = match[2] ?? ''
    parts.push(
      blog
        ? {
            kind: 'mention',
            id,
            label: mentionLabel(blog),
            href: `/u/${encodeURIComponent(blog.nickname ?? blog.id)}`,
          }
        : inner
          ? { kind: 'mention', id, label: inner, href: `/u/${id}` }
          : { kind: 'mention', id, label: t('mention.gone'), href: null },
    )
    at = match.index + match[0].length
  }
  if (at < text.length) parts.push({ kind: 'text', text: text.slice(at) })
  return parts
}

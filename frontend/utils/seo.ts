// What search engines and link previews read about a post, a blog and a topic (E17-01, spec.md §6, ADR-0207): the title,
// the description, the Open Graph tags and the schema.org markup of a post. Plain functions of what the page already
// loaded; the pages give their answers to useSeoMeta and useHead, rendered on the server. They are called only for
// what a guest may read: a post that is not published and a hidden blog get none of it.
import brand from '../../brand/brand.json'
import { postPath, subsitePath, type Post } from '../api/posts'
import { blogPath, blogTitle, type Profile } from '../api/profiles'
import { locale, t } from '../i18n'
import { footnoteSources, plainText } from './footnotes'
import { cleanInlineHtml } from './inline-html'
import { postJsonLd } from './post-json-ld'

/** The picture of a link to a page without its own: the brand's mark, drawn by server/routes/share-image.png.ts. */
export const shareImagePath = '/share-image.png'
export const shareImageWidth = 1200
export const shareImageHeight = 630

/** The longest description, in characters people see: what a search result and a link preview show whole. */
export const descriptionLength = 200

/** The longest title taken from the text of a post without one. */
export const textTitleLength = 70

// Made when first needed: not while the site starts (#689).
let segmenter: Intl.Segmenter | undefined
const graphemes = () => (segmenter ??= new Intl.Segmenter(locale, { granularity: 'grapheme' }))

/** The text whole, or its beginning up to the last whole word and «…», at most `length` characters with it. */
export function cut(text: string, length: number): string {
  const characters = Array.from(graphemes().segment(text), (part) => part.segment)
  if (characters.length <= length) return text
  const head = characters.slice(0, length - 1).join('')
  // A word is left whole unless it is longer than half of the text.
  const space = characters[length - 1] === ' ' ? head.length : head.lastIndexOf(' ')
  return `${(space > head.length / 2 ? head.slice(0, space) : head).replace(/[\s,;:—–-]+$/, '')}…`
}

// The blocks whose text opens the post. A spoiler is never among them: its text is hidden until the reader asks.
const textBlocks = new Set(['paragraph', 'list', 'quote', 'callout', 'warning'])
// What names a post without such text: headings and the captions of pictures and videos.
const captionBlocks = new Set(['header', 'image', 'gallery', 'video', 'audio', 'embed'])

type SeoPost = Pick<Post, 'title' | 'body' | 'mentions' | 'repostText'>

/** The beginning of the post's own text without markup, mentions as names; '' for a post without text. */
export function postExcerpt(post: SeoPost, length: number): string {
  // What the reposter wrote is plain text (ADR-0117).
  if (post.repostText) return cut(post.repostText.replace(/\s+/g, ' ').trim(), length)
  const blocks = (post.body as { blocks?: unknown }).blocks
  const read = (types: Set<string>) =>
    (Array.isArray(blocks) ? (blocks as { type?: string; data?: Record<string, unknown> }[]) : [])
      .filter((block) => types.has(block?.type ?? ''))
      .flatMap(({ type, data }) =>
        type === 'list' ? (Array.isArray(data?.items) ? data.items : []) : [data?.text ?? data?.caption],
      )
      .filter((html): html is string => typeof html === 'string')
      .map((html) => plainText(cleanInlineHtml(html, post.mentions ?? {})))
      .filter((text) => text.length > 0)
      .join(' ')
  return cut(read(textBlocks) || read(captionBlocks), length)
}

/** The title of the post's page: its own, else the beginning of its text, else «Пост». */
export function postTitle(post: SeoPost): string {
  return post.title?.trim() || postExcerpt(post, textTitleLength) || t('post.post')
}

/**
 * Whether the post is a scholarly article (schema.org ScholarlyArticle): it has a title and names at least one source
 * with an address in its footnotes. Any other post is an Article.
 */
export function isScholarly(post: Pick<Post, 'title' | 'body'>): boolean {
  return Boolean(post.title?.trim()) && footnoteSources(post.body).length > 0
}

/** The title, the description and the Open Graph tags of a published post, as useSeoMeta takes them. */
export function postMeta(found: { post: Post; blog: Profile; author: Profile | null }, origin: string) {
  const { post, blog, author } = found
  const title = postTitle(post)
  const description =
    postExcerpt(post, descriptionLength) || t('seo.postDescription', { blog: blogTitle(blog) })
  const image = post.openGraphImage ?? post.cover?.openGraphImage
  return {
    title,
    description,
    ogType: 'article' as const,
    ogTitle: title,
    ogDescription: description,
    ogUrl: `${origin}${postPath(blog, post)}`,
    ogImage: image ?? `${origin}${shareImagePath}`,
    ogImageWidth: shareImageWidth,
    ogImageHeight: shareImageHeight,
    articlePublishedTime: post.publishedAt ?? undefined,
    articleModifiedTime: post.editedAt ?? undefined,
    articleAuthor: author ? [`${origin}${blogPath(author)}`] : undefined,
    twitterCard: 'summary_large_image' as const,
  }
}

/** The schema.org markup of a published post as the text of its script element (post-json-ld.ts). */
export function postMarkup(
  found: { post: Post; blog: Profile; author: Profile | null },
  origin: string,
): string {
  const { post, author } = found
  const meta = postMeta(found, origin)
  return postJsonLd({
    scholarly: isScholarly(post),
    title: meta.title,
    description: meta.description,
    url: meta.ogUrl,
    document: post.body,
    publishedAt: post.publishedAt,
    // When the author last changed the text (ADR-0156): a pin or a moderator's mark is not a new version.
    updatedAt: post.editedAt ?? post.publishedAt,
    image: meta.ogImage,
    author: author ? { name: blogTitle(author), url: `${origin}${blogPath(author)}` } : null,
    publisher: { name: brand.name, url: `${origin}/`, logo: `${origin}${shareImagePath}` },
  })
}

/** The title, the description and the Open Graph tags of a blog or a topic that is not hidden. */
export function blogMeta(profile: Profile, origin: string) {
  const title = blogTitle(profile)
  const topic = profile.type === 'topic'
  const description =
    profile.description?.replace(/\s+/g, ' ').trim() ||
    t(topic ? 'seo.topicDescription' : 'seo.blogDescription', { blog: title })
  const image = profile.openGraphImage
  return {
    title,
    description,
    ogType: topic ? ('website' as const) : ('profile' as const),
    ogTitle: title,
    ogDescription: description,
    ogUrl: `${origin}${subsitePath(profile)}`,
    ogImage: image ?? `${origin}${shareImagePath}`,
    // The avatar is a square of its own size, at most 512 pixels: only the brand's picture has a known one.
    ogImageWidth: image ? undefined : shareImageWidth,
    ogImageHeight: image ? undefined : shareImageHeight,
    twitterCard: image ? ('summary' as const) : ('summary_large_image' as const),
  }
}

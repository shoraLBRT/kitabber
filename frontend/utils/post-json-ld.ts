// The schema.org markup of a published post (E05-27, ADR-0152; E17-01, ADR-0207): an `Article`, or a `ScholarlyArticle`
// for an article with sources, with its title, description, address, dates, picture, author and publisher, and the sources of its footnotes that have an address as `citation` (`CreativeWork` with its name and url). It goes in
// the page's head as `<script type="application/ld+json">`, which the CSP plugin gives the page's nonce (ADR-0141).
import { footnoteSources } from './footnotes'

export interface PostJsonLdInput {
  /** A ScholarlyArticle rather than an Article (isScholarly, utils/seo.ts). */
  scholarly?: boolean
  title: string
  description?: string
  url: string
  document: unknown
  publishedAt?: string | null
  updatedAt?: string | null
  image?: string | null
  /** The author's personal blog. */
  author?: { name: string; url: string } | null
  publisher?: { name: string; url: string; logo: string }
}

/** The Article of a post as a plain object. */
export function postArticle(input: PostJsonLdInput): Record<string, unknown> {
  const citation = footnoteSources(input.document).map((source) => ({
    '@type': 'CreativeWork',
    name: source.name,
    url: source.url,
  }))
  return {
    '@context': 'https://schema.org',
    '@type': input.scholarly ? 'ScholarlyArticle' : 'Article',
    headline: input.title,
    ...(input.description ? { description: input.description } : {}),
    url: input.url,
    mainEntityOfPage: input.url,
    ...(input.publishedAt ? { datePublished: input.publishedAt } : {}),
    ...(input.updatedAt ? { dateModified: input.updatedAt } : {}),
    ...(input.image ? { image: input.image } : {}),
    ...(input.author ? { author: { '@type': 'Person', ...input.author } } : {}),
    ...(input.publisher ? { publisher: { '@type': 'Organization', ...input.publisher } } : {}),
    ...(citation.length > 0 ? { citation } : {}),
  }
}

/**
 * The Article as the text of a script element. `<`, `>` and `&` are written as JSON escapes, so a
 * title or a source that holds `</script>` or `<!--` cannot end the element or open a comment: the text stays the same
 * JSON when read.
 */
export function postJsonLd(input: PostJsonLdInput): string {
  return JSON.stringify(postArticle(input))
    .replace(/</g, '\\u003c')
    .replace(/>/g, '\\u003e')
    .replace(/&/g, '\\u0026')
}

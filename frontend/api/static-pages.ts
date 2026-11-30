// The static pages (E15-15, FR-MOD, ADR-0178): «О проекте», «Правила», the privacy policy and the rules of
// recommendations. The API gives a page's current text, or the placeholder while the administration has saved none;
// the site renders it on its server, and a move between pages in the browser asks through /bff/static-page.
import type { ApiClient, components } from './client'

export type StaticPage = components['schemas']['StaticPageView']

/** The addresses of the static pages, as the API names them; each page lives at `/<slug>`. */
export const staticPageSlugs = ['about', 'rules', 'privacy', 'recommendations'] as const
export type StaticPageSlug = (typeof staticPageSlugs)[number]

export function isStaticPageSlug(value: unknown): value is StaticPageSlug {
  return typeof value === 'string' && (staticPageSlugs as readonly string[]).includes(value)
}

/** What the page shows: the page, or that the API could not give it. */
export type StaticPageLookup = { status: 'found'; page: StaticPage } | { status: 'error' }

/** The page at `slug`; a failed call or an answer without a page is an error the page offers to retry. */
export async function loadStaticPage(client: ApiClient, slug: StaticPageSlug): Promise<StaticPageLookup> {
  try {
    const { data } = await client.GET('/api/v1/pages/{slug}', { params: { path: { slug } } })
    return data ? { status: 'found', page: data } : { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

/** A piece of a page's text as the page draws it. */
export type StaticPageBlock =
  | { kind: 'heading'; text: string }
  | { kind: 'paragraph'; lines: string[] }
  | { kind: 'list'; items: string[] }

/**
 * The text of a page in pieces (ADR-0178): pieces are split by an empty line; a piece whose first line starts with
 * `## ` is a heading, one whose every line starts with `- ` is a list, anything else a paragraph whose lines keep their
 * breaks. The text is plain: nothing in it is HTML, so the page draws it as text and never as markup.
 */
export function staticPageBlocks(body: string): StaticPageBlock[] {
  return body
    .replace(/\r\n?/g, '\n')
    .split(/\n\s*\n/)
    .map((piece) =>
      piece
        .split('\n')
        .map((line) => line.trim())
        .filter((line) => line.length > 0),
    )
    .filter((lines) => lines.length > 0)
    .flatMap((lines): StaticPageBlock[] => {
      const [first, ...rest] = lines as [string, ...string[]]
      if (first.startsWith('## ')) {
        const heading: StaticPageBlock = { kind: 'heading', text: first.slice(3).trim() }
        return rest.length > 0 ? [heading, ...staticPageBlocks(rest.join('\n'))] : [heading]
      }
      if (lines.every((line) => line.startsWith('- ')))
        return [{ kind: 'list', items: lines.map((line) => line.slice(2).trim()) }]
      return [{ kind: 'paragraph', lines }]
    })
}

// The API calls of «Страницы» (#169, ADR-0178): the static pages of the site with their history of edits, under
// settings.manage (an admin's). Each save is a new revision; one made from a revision that is no longer the current
// one is refused (pages.revision_conflict), so two admins never overwrite each other unseen.
import type { ApiClient, components } from './client'
import type { Change } from './topics'

export type StaticPageSummary = components['schemas']['AdminStaticPageSummary']
export type StaticPage = components['schemas']['StaticPageView']
export type StaticPageRevision = components['schemas']['StaticPageRevisionView']

/** The rules of a text, as the API checks them (ADR-0178). */
export const titleMaxLength = 120
export const bodyMaxLength = 50_000

/** The address of a page on the site. */
export const sitePath = (slug: string) => `/${slug}`

/** Why the text would not be taken, by field; empty when it looks right. */
export function pageProblems(title: string, body: string): Record<string, string> {
  const problems: Record<string, string> = {}
  const trimmed = title.trim()
  if (trimmed.length === 0 || trimmed.length > titleMaxLength) {
    problems.title = `Заголовок — от 1 до ${titleMaxLength} символов.`
  }
  const text = body.trim()
  if (text.length === 0 || text.length > bodyMaxLength) {
    problems.body = `Текст — от 1 до ${bodyMaxLength} символов.`
  }
  return problems
}

function failure(response: Response, error: unknown): { ok: false; code: string; message?: string } {
  const problem = error as { code?: string; detail?: string; errors?: Record<string, string[]> } | undefined
  const message = Object.values(problem?.errors ?? {})[0]?.[0] ?? problem?.detail
  return { ok: false, code: problem?.code ?? String(response.status), message }
}

export async function staticPages(api: ApiClient): Promise<Change<StaticPageSummary[]>> {
  const { data, error, response } = await api.GET('/api/v1/admin/pages')
  return data ? { ok: true, value: data } : failure(response, error)
}

/** The current text of a page: the one the site shows, the placeholder while none is saved. */
export async function staticPage(api: ApiClient, slug: string): Promise<Change<StaticPage>> {
  const { data, error, response } = await api.GET('/api/v1/pages/{slug}', { params: { path: { slug } } })
  return data ? { ok: true, value: data } : failure(response, error)
}

export async function revisions(api: ApiClient, slug: string): Promise<Change<StaticPageRevision[]>> {
  const { data, error, response } = await api.GET('/api/v1/admin/pages/{slug}/revisions', {
    params: { path: { slug } },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

/** Saves a new text made from `revision`; the answer is the page as the site now shows it. */
export async function savePage(
  api: ApiClient,
  slug: string,
  text: { title: string; body: string; revision: number },
): Promise<Change<StaticPage>> {
  const { data, error, response } = await api.PUT('/api/v1/admin/pages/{slug}', {
    params: { path: { slug } },
    body: { ...text, title: text.title.trim() },
  })
  return data ? { ok: true, value: data } : failure(response, error)
}

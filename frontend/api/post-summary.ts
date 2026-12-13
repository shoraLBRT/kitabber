// The automatic summary of a long post (E17-11, ADR-0271): the reader sees it above the text with the mark that a model
// wrote it; its author also sees whether it is being written or failed, and turns it off or on. The author's calls need
// the person's access token, which only the site's server holds (ADR-0018), so the browser goes through
// /bff/post-summary (server/routes/bff/post-summary.*.ts); a guest's read goes the same way without a token.
import type { ApiClient } from './client'
import type { components } from './schema'

export type PostSummary = components['schemas']['PostSummaryView']

/** What the summary block shows: the read's own states and the API's answer. */
export type PostSummaryState =
  { status: 'loading' } | { status: 'error' } | { status: 'found'; summary: PostSummary }

/** GET /posts/{id}/summary: the summary, or null when it could not be read. */
export async function loadPostSummary(client: ApiClient, postId: string): Promise<PostSummary | null> {
  try {
    const { data } = await client.GET('/api/v1/posts/{id}/summary', { params: { path: { id: postId } } })
    return data ?? null
  } catch {
    return null
  }
}

/** PUT /posts/{id}/summary: the author's switch; the summary as it now is, or null when it was not saved. */
export async function switchPostSummary(
  client: ApiClient,
  postId: string,
  enabled: boolean,
): Promise<PostSummary | null> {
  try {
    const { data } = await client.PUT('/api/v1/posts/{id}/summary', {
      params: { path: { id: postId } },
      body: { enabled },
    })
    return data ?? null
  } catch {
    return null
  }
}

export interface PostSummaryApi {
  load(postId: string): Promise<PostSummary | null>
  switch(postId: string, enabled: boolean): Promise<PostSummary | null>
}

/** The browser's calls, through the site's server. */
export function postSummaryApi(): PostSummaryApi {
  const path = '/bff/post-summary'
  // A failed call, a thrown one too, is null: the block shows the error.
  const call = async (run: () => Promise<PostSummary>) => {
    try {
      return await run()
    } catch {
      return null
    }
  }
  return {
    load: (id) => call(() => $fetch<PostSummary>(path, { query: { id } })),
    switch: (id, enabled) => call(() => $fetch<PostSummary>(path, { method: 'PUT', body: { id, enabled } })),
  }
}

/** Whether the block has anything to show: a reader sees only a written summary, its author every state but «none». */
export function summaryShown(summary: PostSummary): boolean {
  return summary.state === 'ready' || (summary.manageable && summary.state !== 'none')
}

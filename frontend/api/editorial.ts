// The widget «Материалы редакции» above the main feeds (E08-11, FR-FEED, ADR-0196): the published posts the editorial
// staff marked materials of the platform in the admin panel (ADR-0194), the latest marked first. The server reads them
// for everyone and leaves out what the reader hid and the authors they blocked.
import type { ApiClient, components } from './client'

export type EditorialFeed = components['schemas']['EditorialFeedView']

/** How many materials the widget shows. */
export const editorialShown = 5

/** The widget's materials, or `null` when the API cannot give them. */
export async function loadEditorialFeed(client: ApiClient): Promise<EditorialFeed | null> {
  try {
    const { data } = await client.GET('/api/v1/feeds/editorial', {
      params: { query: { limit: editorialShown } },
    })
    return data ?? null
  } catch {
    return null
  }
}

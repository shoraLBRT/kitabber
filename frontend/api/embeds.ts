// What a link pasted into the «Эмбед» block becomes (E05-14, ADR-0140). GET /editor/embeds says whether the link is on
// the server's allow list and gives the service, the content's id and the canonical link; GET /link-preview (ADR-0138)
// gives the title. A link off the list is `card`: the editor makes it a «Ссылка-карточка» block (ADR-0144).
import type { ApiClient } from './client'

export type EmbedResolution =
  | { status: 'embed'; service: string; id: string; url: string; title: string }
  | { status: 'card'; url: string; title: string }
  | { status: 'invalid' | 'unauthorized' | 'error' }

export async function resolveEmbed(client: ApiClient, url: string): Promise<EmbedResolution> {
  try {
    const { data, response } = await client.GET('/api/v1/editor/embeds', { params: { query: { url } } })
    if (response.status === 401) return { status: 'unauthorized' }
    if (response.status === 400) return { status: 'invalid' }
    if (data) {
      return {
        status: 'embed',
        service: data.service,
        id: data.id,
        url: data.url,
        title: await titleOf(client, data.url),
      }
    }
    // The editor turns it into a «Ссылка-карточка» block, which asks for the whole card itself (ADR-0144).
    if (response.status === 422) return { status: 'card', url, title: '' }
    return { status: 'error' }
  } catch {
    return { status: 'error' }
  }
}

async function titleOf(client: ApiClient, url: string): Promise<string> {
  try {
    const { data } = await client.GET('/api/v1/link-preview', { params: { query: { url } } })
    return data?.title ?? ''
  } catch {
    return ''
  }
}

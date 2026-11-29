// The «Ссылка-карточка» block (E05-13, ADR-0144): POST /link-cards makes the card of a link on the server — the page
// read under the SSRF rules, its picture copied as the author's upload — so the editor shows what readers will. A link
// without a preview stays a plain address. Saving the post fills the block on the server again, from the same card.
import type { ApiClient } from './client'

export interface LinkCardData {
  url: string
  title: string
  description: string
  siteName: string
  /** The copied picture, an upload of the author; '' without one. */
  image: string
}

export type LinkCardResolution =
  | { status: 'card'; card: LinkCardData; host: string; imageUrl: string | null }
  | { status: 'plain'; url: string }
  | { status: 'invalid' | 'unauthorized' | 'error' }

export async function makeLinkCard(client: ApiClient, url: string): Promise<LinkCardResolution> {
  try {
    const { data, response } = await client.POST('/api/v1/link-cards', { body: { url } })
    if (response.status === 401) return { status: 'unauthorized' }
    if (response.status === 400) return { status: 'invalid' }
    if (response.status === 422) return { status: 'plain', url }
    if (!data) return { status: 'error' }
    return {
      status: 'card',
      card: {
        url: data.url,
        title: data.title ?? '',
        description: data.description ?? '',
        siteName: data.siteName ?? '',
        image: data.image ?? '',
      },
      host: data.host,
      imageUrl: data.imageUrl,
    }
  } catch {
    return { status: 'error' }
  }
}

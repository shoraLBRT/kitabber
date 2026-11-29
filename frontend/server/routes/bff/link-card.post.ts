// The card of a link pasted into the editor's «Ссылка-карточка» block (E05-13, ADR-0144): POST /link-cards with the
// person's access token (ADR-0018). The answer is the outcome (a card, a plain address, why neither), not the API's.
import { makeLinkCard, type LinkCardResolution } from '~/api/link-cards'

export default defineEventHandler(async (event): Promise<LinkCardResolution> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  const url = typeof body.url === 'string' ? body.url.trim() : ''
  if (url === '') return { status: 'invalid' }
  if (!event.context.auth) return { status: 'unauthorized' }
  return await makeLinkCard(ownApiClient(event), url)
})

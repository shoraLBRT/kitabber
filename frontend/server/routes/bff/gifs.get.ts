// A page of the GIF search (E06-11, ADR-0162): GET /gifs/search with the person's access token (ADR-0018). Without a
// query the trending GIFs; the answer is the outcome, not the API's.
import { searchGifs, type GifPage } from '~/api/gifs'

export default defineEventHandler(async (event): Promise<GifPage> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) return { status: 'unauthorized' }
  const { q, cursor } = getQuery(event)
  return await searchGifs(
    ownApiClient(event),
    typeof q === 'string' ? q : '',
    typeof cursor === 'string' && cursor !== '' ? cursor : null,
  )
})

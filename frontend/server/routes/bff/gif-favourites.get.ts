// The person's favourite GIFs (E06-11, ADR-0162): GET /gifs/favourites with the access token (ADR-0018).
import { loadGifFavourites, type GifPage } from '~/api/gifs'

export default defineEventHandler(async (event): Promise<GifPage> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  if (!event.context.auth) return { status: 'unauthorized' }
  return await loadGifFavourites(ownApiClient(event))
})

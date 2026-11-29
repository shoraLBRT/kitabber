// Removes a GIF from the person's favourites (E06-11, ADR-0162): DELETE /gifs/favourites/{id} with the access token.
import { dropGif, type GifKeep } from '~/api/gifs'

export default defineEventHandler(async (event): Promise<GifKeep> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const id = getQuery(event).id
  if (typeof id !== 'string' || id === '') return { status: 'invalid' }
  if (!event.context.auth) return { status: 'unauthorized' }
  return await dropGif(ownApiClient(event), id)
})

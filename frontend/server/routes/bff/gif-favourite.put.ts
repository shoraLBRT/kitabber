// Keeps a GIF among the person's favourites (E06-11, ADR-0162): PUT /gifs/favourites with the access token.
import { keepGif, type GifKeep } from '~/api/gifs'

export default defineEventHandler(async (event): Promise<GifKeep> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  if (typeof body.ref !== 'string' || body.ref === '') return { status: 'invalid' }
  if (!event.context.auth) return { status: 'unauthorized' }
  return await keepGif(ownApiClient(event), body.ref)
})

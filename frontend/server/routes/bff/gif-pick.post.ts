// Picks a GIF (E06-11, ADR-0162): POST /gifs/pick with the access token copies it into the storage as the person's
// own picture; the comment then attaches it like any uploaded picture (ADR-0139).
import { pickGif, type GifPick } from '~/api/gifs'

export default defineEventHandler(async (event): Promise<GifPick> => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const body = (await readBody<Record<string, unknown>>(event)) ?? {}
  if (typeof body.ref !== 'string' || body.ref === '') return { status: 'invalid' }
  if (!event.context.auth) return { status: 'unauthorized' }
  return await pickGif(ownApiClient(event), body.ref)
})

// Where the processing of the person's own video is (E06-14, ADR-0136): the editor's «Видео» block asks here when it is
// drawn with a video already uploaded, right after the upload, after a break in the realtime channel, and when no
// `media.video` event (ADR-0135) comes for long: an event may be lost. GET /media/{id}/video with the person's access token (ADR-0018); a guest or another's video is `null`.
import { loadVideoState } from '~/api/media'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const media = getQuery(event).media
  if (typeof media !== 'string' || media === '')
    throw createError({ statusCode: 400, message: 'The video is missing' })
  if (!event.context.auth) return { video: null }
  return { video: await loadVideoState(ownApiClient(event), media) }
})

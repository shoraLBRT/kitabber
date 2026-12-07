// A signed-in person's upload through the site's server (BFF, ADR-0018) to the media service (ADR-0030): the browser's
// multipart body goes on to POST /media as a stream with the person's access token (#491, server/utils/upload-stream).
// A body declared larger than the limit is refused before a byte is read; one that turns out larger is broken off.
import type { H3Event } from 'h3'
import type { MediaUpload } from '~/api/media'
import { childTraceparent, newTraceContext } from '~/api/trace'
import { forwardUpload } from './upload-stream'

/** The upload goes to POST /media; with `forMessage`, to POST /media/private, for a private message (ADR-0215). */
export async function forwardOwnUpload(
  event: H3Event,
  maxBytes: number,
  forMessage = false,
): Promise<MediaUpload> {
  setResponseHeader(event, 'cache-control', 'no-store')
  const headers = ownApiHeaders(event)
  const contentLength = getRequestHeader(event, 'content-length')
  const outcome =
    Number(contentLength ?? 0) > maxBytes
      ? ({ status: 'too-large' } as const)
      : await forwardUpload({
          url: `${useRuntimeConfig().apiBase}/api/v1/media${forMessage ? '/private' : ''}`,
          headers: { ...headers, traceparent: childTraceparent(newTraceContext()) },
          contentType: multipartType(event),
          contentLength,
          body: event.node.req,
          maxBytes,
        })
  // The rest of a refused body is not read: the connection closes after the answer instead.
  if (outcome.status === 'too-large') setResponseHeader(event, 'connection', 'close')
  return outcome
}

function multipartType(event: H3Event): string {
  const type = getRequestHeader(event, 'content-type')
  if (!type?.toLowerCase().startsWith('multipart/form-data'))
    throw createError({ statusCode: 400, message: 'The file is missing' })
  return type
}

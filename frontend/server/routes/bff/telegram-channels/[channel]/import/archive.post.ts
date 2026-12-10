// The import of a channel from a Telegram Desktop export (E19-08, ADR-0253): POST …/channels/{channel}/import/archive.
// The browser's multipart body is streamed to the API unread, as an upload to the media library is, and stopped once it
// passes the API's limit (1 GiB and the form around it): 413 archive_too_large. The API's answer and status are passed
// on (422 for an archive that is not the linked channel's export, 409 while an import runs); the API unreachable: 502.
import { channelArchiveMaxBytes } from '~/api/telegram-channels'
import { childTraceparent, newTraceContext } from '~/api/trace'
import { forwardStream } from '../../../../../utils/upload-stream'

const maxBytes = channelArchiveMaxBytes + 64 * 1024

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const contentType = getRequestHeader(event, 'content-type')
  if (!contentType?.toLowerCase().startsWith('multipart/form-data'))
    throw createError({ statusCode: 400, message: 'The archive is missing' })
  const contentLength = getRequestHeader(event, 'content-length')
  const channel = encodeURIComponent(getRouterParam(event, 'channel') ?? '')
  const outcome =
    Number(contentLength ?? 0) > maxBytes
      ? ({ status: 'too-large' } as const)
      : await forwardStream({
          url: `${useRuntimeConfig().apiBase}/api/v1/profiles/me/channels/${channel}/import/archive`,
          headers: { ...ownApiHeaders(event), traceparent: childTraceparent(newTraceContext()) },
          contentType,
          contentLength,
          body: event.node.req,
          maxBytes,
        })
  if (outcome.status === 'too-large') {
    setResponseHeader(event, 'connection', 'close')
    setResponseStatus(event, 413)
    return { status: 413, code: 'archive_too_large' }
  }
  setResponseStatus(event, outcome.status === 0 ? 502 : outcome.status)
  return outcome.body
})

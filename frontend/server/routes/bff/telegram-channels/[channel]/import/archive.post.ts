// The import of a channel from a Telegram Desktop export (E19-08, ADR-0253): POST …/channels/{channel}/import/archive.
// The browser's multipart body is streamed to the API unread, as an upload to the media library is, and stopped once it
// passes the API's limit (1 GiB and the form around it): 413 archive_too_large. The API's answer and status are passed
// on (422 for an archive that is not the linked channel's export, 409 while an import runs); the API unreachable: 502.
import { channelArchiveMaxBytes } from '~/api/telegram-channels'
import { childTraceparent, newTraceContext } from '~/api/trace'
import { limitedBody } from '../../../../../utils/upload-stream'

const maxBytes = channelArchiveMaxBytes + 64 * 1024
const tooLarge = { status: 413, code: 'archive_too_large' }

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const type = getRequestHeader(event, 'content-type')
  if (!type?.toLowerCase().startsWith('multipart/form-data'))
    throw createError({ statusCode: 400, message: 'The archive is missing' })
  const contentLength = getRequestHeader(event, 'content-length')
  if (Number(contentLength ?? 0) > maxBytes) return refuse()
  const channel = encodeURIComponent(getRouterParam(event, 'channel') ?? '')
  const body = limitedBody(event.node.req, maxBytes)
  const headers: Record<string, string> = {
    ...ownApiHeaders(event),
    traceparent: childTraceparent(newTraceContext()),
    accept: 'application/json',
    'content-type': type,
  }
  if (contentLength) headers['content-length'] = contentLength
  try {
    const response = await fetch(
      `${useRuntimeConfig().apiBase}/api/v1/profiles/me/channels/${channel}/import/archive`,
      { method: 'POST', headers, body: body.stream, duplex: 'half' } as RequestInit,
    )
    if (body.exceeded()) return refuse()
    setResponseStatus(event, response.status)
    return await response.json().catch(() => null)
  } catch {
    if (body.exceeded()) return refuse()
    setResponseStatus(event, 502)
    return null
  }

  function refuse() {
    setResponseHeader(event, 'connection', 'close')
    setResponseStatus(event, 413)
    return tooLarge
  }
})

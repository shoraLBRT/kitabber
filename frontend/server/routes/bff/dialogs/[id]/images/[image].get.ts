// A picture of a private message for an <img> of the page (E13-04, ADR-0215): GET /api/v1/dialogs/{id}/images/{image}
// with the person's access token (ADR-0018), streamed. The API gives the bytes only to the two participants; without a
// session the answer is 401, for anyone else 404. The browser may keep the bytes but asks here before each showing
// (`no-cache` with the API's tag), and no shared cache may keep them.
import { fetchMessageImage } from '~/api/messages'
import { childTraceparent, newTraceContext } from '~/api/trace'

const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/iu
const passed = [
  'content-type',
  'content-length',
  'etag',
  'x-content-type-options',
  'content-security-policy',
  'cross-origin-resource-policy',
]

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-cache')
  const headers: Record<string, string> = {
    ...ownApiHeaders(event),
    traceparent: childTraceparent(newTraceContext()),
  }
  const image = getRouterParam(event, 'image') ?? ''
  if (!uuid.test(image)) throw createError({ statusCode: 404, message: 'No such picture' })
  const known = getRequestHeader(event, 'if-none-match')
  if (known) headers['if-none-match'] = known

  const response = await fetchMessageImage(useRuntimeConfig().apiBase, dialogIdOf(event), image, headers)
  if (response?.status === 304) {
    setResponseStatus(event, 304)
    return null
  }
  if (!response?.ok || !response.body) {
    await response?.body?.cancel()
    throw createError({ statusCode: response && !response.ok ? response.status : 502, message: 'No picture' })
  }
  for (const name of passed) {
    const value = response.headers.get(name)
    if (value) setResponseHeader(event, name, value)
  }
  return sendStream(event, response.body)
})

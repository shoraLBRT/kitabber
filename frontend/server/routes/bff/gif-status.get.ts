// Whether the GIF search is on (E06-11, ADR-0162): GET /gifs/status is public; off without the provider's key, and off
// when the API cannot be reached, so the «GIF» button is never shown by mistake.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { loadGifStatus } from '~/api/gifs'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
  })
  return { enabled: await loadGifStatus(client) }
})

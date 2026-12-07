// The one-click unsubscription of the mail providers (E12-08, ADR-0214, RFC 8058): they POST to the address of the header
// List-Unsubscribe, without cookies and without a person. The signed token of the address is the whole right, so there is
// no session to ride on and the body is not read. A GET of the same address is the page with the button
// (pages/unsubscribe.vue): scanners of mail open links, and opening one must not unsubscribe.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { unsubscribeApi } from '~/api/unsubscribe'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'no-store')
  const token = getQuery(event).token
  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
  })
  const result = await unsubscribeApi(client).unsubscribe(typeof token === 'string' ? token : '')
  setResponseStatus(event, result.status === 0 ? 502 : result.status)
  return null
})

// A static page after the first render (E15-15, ADR-0178): when the person moves to another static page in the browser,
// it asks here and the server asks the API. The pages are the same for everyone, so no token is sent.
import { createApiClient } from '~/api/client'
import { forwardedHeaders } from '~/api/forwarded'
import { isStaticPageSlug, loadStaticPage } from '~/api/static-pages'

export default defineEventHandler(async (event) => {
  setResponseHeader(event, 'cache-control', 'private, no-store')
  const slug = getQuery(event).slug
  if (!isStaticPageSlug(slug)) throw createError({ statusCode: 400, message: 'The page is unknown' })
  const client = createApiClient({
    baseUrl: useRuntimeConfig().apiBase,
    headers: forwardedHeaders(getRequestHeader(event, 'x-forwarded-for')),
  })
  return loadStaticPage(client, slug)
})

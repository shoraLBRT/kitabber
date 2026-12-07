// The index of the sitemap's parts (E17-02, ADR-0208): utils/sitemap.ts.
import { sitemapParts } from '~/api/sitemap'
import { sitemapIndex } from '~/utils/sitemap'
import { guestApiClient, publicFile, siteOrigin, unavailable } from '../utils/public-files'

export default defineEventHandler(async (event) => {
  const parts = await sitemapParts(guestApiClient(event)).catch(() => {
    throw unavailable()
  })
  return publicFile(event, 'application/xml', 600, sitemapIndex(parts, siteOrigin(event)))
})

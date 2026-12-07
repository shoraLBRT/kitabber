// What crawlers may fetch and where the sitemap is (E17-02, ADR-0208): utils/sitemap.ts.
import { robotsText } from '~/utils/sitemap'
import { publicFile, siteOrigin } from '../utils/public-files'

export default defineEventHandler((event) =>
  publicFile(event, 'text/plain', 3600, robotsText(siteOrigin(event))),
)

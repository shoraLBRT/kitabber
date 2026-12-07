// The page the service worker keeps for when the site cannot be reached (E17-03, ADR-0209): server/utils/offline-page.ts.
import { offlinePage, offlinePageCsp } from '../utils/offline-page'

export default defineEventHandler((event) => {
  setResponseHeader(event, 'content-type', 'text/html; charset=utf-8')
  setResponseHeader(event, 'cache-control', 'no-cache')
  setResponseHeader(event, 'content-security-policy', offlinePageCsp)
  return offlinePage
})

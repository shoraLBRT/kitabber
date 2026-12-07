// The web app manifest (E17-03, ADR-0209): with it browsers install the site on the home screen.
import { webManifest } from '~/utils/web-manifest'

export default defineEventHandler((event) => {
  setResponseHeader(event, 'content-type', 'application/manifest+json; charset=utf-8')
  setResponseHeader(event, 'cache-control', 'public, max-age=3600')
  return JSON.stringify(webManifest())
})
